using Yarn;
using Yarn.Markup;
using Yarn.Saliency;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Pure in-memory, single-threaded, pull-based deterministic narrative stepper built on Yarn Spinner 3's
/// <see cref="Dialogue"/>. Never invokes host write callbacks during <see cref="Step"/>; all transitions are
/// explicitly driven by the host via <see cref="Step"/>, <see cref="AdvanceLine"/>, <see cref="SelectOption"/>,
/// <see cref="SelectOptionById"/>, <see cref="CompleteCommand"/>, and <see cref="Abort"/>.
/// </summary>
public sealed class NarrativeStepper : IDisposable
{
    private const int MaxConsecutiveZeroWaitNodeTransitions = 256;

    private enum PendingResumeKind
    {
        None = 0,
        Line = 1,
        Option = 2,
        Command = 3,
    }

    private sealed class NodeExecutionFrame(string nodeTitle)
    {
        public string NodeTitle { get; } = nodeTitle;

        public int CommandCursor;
    }

    private readonly CompiledNarrativeBundle _bundle;
    private readonly NarrativeSchemaRegistry? _schema;
    private readonly string _startNodeTitle;
    private readonly string _localeCode;
    private readonly Dictionary<string, NarrativeQueryHandler> _queryHandlers;
    private readonly MemoryVariableStore _variableStore;
    private readonly Dialogue _dialogue;
    private readonly LineParser _lineParser;
    private readonly CancellationTokenSource _stopCts = new();
    private readonly Stack<NodeExecutionFrame> _nodeStack = new();

    private Task? _dialogueTask;
    private TaskCompletionSource? _pendingLineTcs;
    private TaskCompletionSource<int>? _pendingOptionTcs;
    private TaskCompletionSource? _pendingCommandTcs;
    private CancellationTokenRegistration _pendingCancelRegistration;

    private PendingResumeKind _pendingResume;
    private int _selectedYarnOptionId = Dialogue.NoOptionSelected;
    private long _nextCommandToken;
    private NarrativeCommandToken _lastCompletedCommandToken;
    private int _consecutiveZeroWaitNodeTransitions;
    private bool _isInVmExecution;
    private bool _isSkipMode;
    private bool _disposed;
    private string? _abortReason;
    private string? _lastMissingQueryName;
    private NarrativeDiagnostic? _pendingFault;
    private NarrativeStep _currentStep;

    public NarrativeStepper(
        CompiledNarrativeBundle bundle,
        string startNodeTitle,
        NarrativeStepperOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (string.IsNullOrWhiteSpace(startNodeTitle))
        {
            throw new ArgumentException("Start node title cannot be null or whitespace.", nameof(startNodeTitle));
        }

        var trimmedStartNode = startNodeTitle.Trim();
        var program = bundle.Program;
        if (!program.Nodes.ContainsKey(trimmedStartNode))
        {
            throw new ArgumentException(
                $"Start node '{trimmedStartNode}' does not exist in the compiled narrative bundle.",
                nameof(startNodeTitle));
        }

        _bundle = bundle;
        _schema = options?.Schema ?? bundle.Schema;
        _startNodeTitle = trimmedStartNode;
        _localeCode = string.IsNullOrWhiteSpace(options?.LocaleCode) ? "en" : options!.LocaleCode.Trim();
        _queryHandlers = BuildQueryHandlers(options?.QueryHandlers);
        _variableStore = new MemoryVariableStore();
        _lineParser = new LineParser();

        var responder = new StepperResponder(this);
        _dialogue = new Dialogue(_variableStore)
        {
            Program = program,
            Responder = responder,
            ContentSaliencyStrategy = new BestSaliencyStrategy(),
        };

        SeedInitialVariables(options?.InitialVariables);

        _currentStep = NarrativeStep.NotStarted(_startNodeTitle);
    }

    public NarrativeStep CurrentStep => _currentStep;

    public bool TryGetVariable(string variableName, out NarrativeValue value)
    {
        if (string.IsNullOrWhiteSpace(variableName))
        {
            value = NarrativeValue.Invalid;
            return false;
        }

        var name = variableName.Trim();
        if (!_variableStore.TryGetValue<object>(name, out var raw) || raw is null)
        {
            value = NarrativeValue.Invalid;
            return false;
        }

        switch (raw)
        {
            case bool b:
                value = NarrativeValue.FromBool(b);
                return true;
            case int i:
                value = NarrativeValue.FromInt(i);
                return true;
            case float f when float.IsFinite(f):
                value = NarrativeValue.FromFloat(f);
                return true;
            case double d when double.IsFinite(d) && float.IsFinite((float)d):
                value = NarrativeValue.FromFloat((float)d);
                return true;
            case string s:
                value = NarrativeValue.FromString(s);
                return true;
            default:
                value = NarrativeValue.Invalid;
                return false;
        }
    }

    /// <summary>
    /// Advances execution synchronously on the calling thread when ready (on initial start or after an explicit
    /// <see cref="AdvanceLine"/>, <see cref="SelectOption"/>, <see cref="SelectOptionById"/>, or <see cref="CompleteCommand"/>),
    /// and is idempotent when still waiting on the host or already in a terminal state.
    /// </summary>
    public NarrativeStep Step()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfReentrant();

        if (_currentStep.IsTerminal)
        {
            return _currentStep;
        }

        if (_currentStep.Kind == NarrativeStepKind.NotStarted)
        {
            RunInVm(() =>
            {
                var vt = _dialogue.StartDialogue(_startNodeTitle, _stopCts.Token);
                _dialogueTask = vt.AsTask();
            });

            FinalizeStepAfterVmYield();
            return _currentStep;
        }

        if (_pendingResume == PendingResumeKind.None)
        {
            return _currentStep;
        }

        var resumeKind = _pendingResume;
        _pendingResume = PendingResumeKind.None;

        switch (resumeKind)
        {
            case PendingResumeKind.Line:
            {
                var tcs = TakePendingTcs(ref _pendingLineTcs);
                if (tcs is not null)
                {
                    RunInVm(() => tcs.TrySetResult());
                }

                break;
            }
            case PendingResumeKind.Option:
            {
                var optionId = _selectedYarnOptionId;
                _selectedYarnOptionId = Dialogue.NoOptionSelected;
                var tcs = TakePendingOptionTcs();
                if (tcs is not null)
                {
                    RunInVm(() => tcs.TrySetResult(optionId));
                }

                break;
            }
            case PendingResumeKind.Command:
            {
                var tcs = TakePendingTcs(ref _pendingCommandTcs);
                if (tcs is not null)
                {
                    RunInVm(() => tcs.TrySetResult());
                }

                break;
            }
        }

        FinalizeStepAfterVmYield();
        return _currentStep;
    }

    /// <summary>
    /// Acknowledges the current dialogue line so the next <see cref="Step"/> advances execution.
    /// Returns <see langword="false"/> if not awaiting a line or already acknowledged.
    /// </summary>
    public bool AdvanceLine()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfReentrant();

        if (_currentStep.Kind != NarrativeStepKind.Line || _pendingResume != PendingResumeKind.None)
        {
            return false;
        }

        _pendingResume = PendingResumeKind.Line;
        return true;
    }

    /// <summary>
    /// Selects a selectable option by its 0-based index in <see cref="NarrativeStep.Options"/> so the next
    /// <see cref="Step"/> resumes along that branch. Returns <see langword="false"/> when out of state,
    /// already selected, or out of range.
    /// </summary>
    public bool SelectOption(int optionIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfReentrant();

        if (_currentStep.Kind != NarrativeStepKind.Options
            || _pendingResume != PendingResumeKind.None
            || optionIndex < 0
            || optionIndex >= _currentStep.Options.Count)
        {
            return false;
        }

        _selectedYarnOptionId = _currentStep.Options[optionIndex].OptionId;
        _pendingResume = PendingResumeKind.Option;
        return true;
    }

    /// <summary>
    /// Selects an available option by its <see cref="NarrativeOption.OptionId"/> so the next <see cref="Step"/>
    /// resumes along that branch. Returns <see langword="false"/> when out of state, already selected, or unavailable.
    /// </summary>
    public bool SelectOptionById(int optionId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfReentrant();

        if (_currentStep.Kind != NarrativeStepKind.Options || _pendingResume != PendingResumeKind.None)
        {
            return false;
        }

        foreach (var option in _currentStep.Options)
        {
            if (option.OptionId == optionId && option.IsAvailable)
            {
                _selectedYarnOptionId = option.OptionId;
                _pendingResume = PendingResumeKind.Option;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Submits a completion receipt for a dispatched command. Rejects invalid, duplicate, stale, or out-of-state
    /// tokens without advancing or mutating stepper state.
    /// </summary>
    public NarrativeCommandReceiptResult CompleteCommand(NarrativeCommandToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfReentrant();

        if (_currentStep.Kind != NarrativeStepKind.Command)
        {
            return new NarrativeCommandReceiptResult(
                NarrativeCommandReceiptStatus.NotAwaitingCommand,
                token,
                NarrativeCommandToken.Invalid);
        }

        var activeToken = _currentStep.Command!.Token;

        if (_pendingResume == PendingResumeKind.Command)
        {
            if (token == _lastCompletedCommandToken)
            {
                return new NarrativeCommandReceiptResult(
                    NarrativeCommandReceiptStatus.DuplicateToken,
                    token,
                    NarrativeCommandToken.Invalid);
            }

            if (token.IsValid && token < _lastCompletedCommandToken)
            {
                return new NarrativeCommandReceiptResult(
                    NarrativeCommandReceiptStatus.StaleToken,
                    token,
                    NarrativeCommandToken.Invalid);
            }

            return new NarrativeCommandReceiptResult(
                NarrativeCommandReceiptStatus.NotAwaitingCommand,
                token,
                NarrativeCommandToken.Invalid);
        }

        if (!token.IsValid)
        {
            return new NarrativeCommandReceiptResult(
                NarrativeCommandReceiptStatus.InvalidToken,
                token,
                activeToken);
        }

        if (token == activeToken)
        {
            _lastCompletedCommandToken = token;
            _pendingResume = PendingResumeKind.Command;
            return new NarrativeCommandReceiptResult(
                NarrativeCommandReceiptStatus.Accepted,
                token,
                activeToken);
        }

        if (token < activeToken)
        {
            return new NarrativeCommandReceiptResult(
                NarrativeCommandReceiptStatus.StaleToken,
                token,
                activeToken);
        }

        return new NarrativeCommandReceiptResult(
            NarrativeCommandReceiptStatus.InvalidToken,
            token,
            activeToken);
    }

    /// <summary>
    /// Immediately aborts dialogue execution, unwinding the underlying Yarn VM synchronously and invalidating
    /// any active command token. Calling <see cref="Abort"/> on an already-terminal stepper returns the existing terminal step.
    /// </summary>
    public NarrativeStep Abort(string? reason = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfReentrant();

        if (_currentStep.IsTerminal)
        {
            return _currentStep;
        }

        _abortReason = reason;
        _pendingResume = PendingResumeKind.None;
        _selectedYarnOptionId = Dialogue.NoOptionSelected;
        _isSkipMode = false;

        CancelAndUnwindDialogue();

        _currentStep = NarrativeStep.Aborted(GetCurrentNodeTitle(), reason);
        return _currentStep;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelAndUnwindDialogue();
        _stopCts.Dispose();
    }

    private static Dictionary<string, NarrativeQueryHandler> BuildQueryHandlers(
        IReadOnlyDictionary<string, NarrativeQueryHandler>? handlers)
    {
        var map = new Dictionary<string, NarrativeQueryHandler>(StringComparer.Ordinal);
        if (handlers is null)
        {
            return map;
        }

        foreach (var (name, handler) in handlers)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("Query handler name cannot be null or whitespace.", nameof(handlers));
            }

            ArgumentNullException.ThrowIfNull(handler);
            map[name.Trim()] = handler;
        }

        return map;
    }

    private void SeedInitialVariables(IReadOnlyDictionary<string, NarrativeValue>? initialVariables)
    {
        if (initialVariables is null)
        {
            return;
        }

        foreach (var (rawName, val) in initialVariables)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                throw new ArgumentException("Variable name cannot be null or whitespace.", nameof(initialVariables));
            }

            var name = rawName.Trim();
            if (!NarrativeRuntimeCommandParser.IsVariableReference(name))
            {
                throw new ArgumentException(
                    $"Variable name '{rawName}' must start with '$' followed by a valid identifier.",
                    nameof(initialVariables));
            }

            if (!val.IsValid)
            {
                throw new ArgumentException(
                    $"Initial value for variable '{name}' must be valid.",
                    nameof(initialVariables));
            }

            if (val.ValueType.IsReferenceDomain)
            {
                _variableStore.SetValue(name, val.AsString());
                continue;
            }

            switch (val.ValueType.ScalarType)
            {
                case NarrativeScalarType.Bool:
                    _variableStore.SetValue(name, val.AsBool());
                    break;
                case NarrativeScalarType.Int:
                    _variableStore.SetValue(name, (float)val.AsInt());
                    break;
                case NarrativeScalarType.Float:
                    _variableStore.SetValue(name, val.AsFloat());
                    break;
                case NarrativeScalarType.String:
                    _variableStore.SetValue(name, val.AsString());
                    break;
            }
        }
    }

    private void RunInVm(Action action)
    {
        _isInVmExecution = true;
        try
        {
            action();
        }
        finally
        {
            _isInVmExecution = false;
        }
    }

    private void ThrowIfReentrant()
    {
        if (_isInVmExecution)
        {
            throw new InvalidOperationException(
                "NarrativeStepper does not allow re-entrant calls while Yarn VM execution is active.");
        }
    }

    private TaskCompletionSource? TakePendingTcs(ref TaskCompletionSource? field)
    {
        _pendingCancelRegistration.Dispose();
        _pendingCancelRegistration = default;
        var tcs = field;
        field = null;
        return tcs;
    }

    private TaskCompletionSource<int>? TakePendingOptionTcs()
    {
        _pendingCancelRegistration.Dispose();
        _pendingCancelRegistration = default;
        var tcs = _pendingOptionTcs;
        _pendingOptionTcs = null;
        return tcs;
    }

    private void CancelAndUnwindDialogue()
    {
        if (!_stopCts.IsCancellationRequested)
        {
            RunInVm(() => _stopCts.Cancel());
        }

        _pendingCancelRegistration.Dispose();
        _pendingCancelRegistration = default;
        _pendingLineTcs = null;
        _pendingOptionTcs = null;
        _pendingCommandTcs = null;

        if (_dialogue.IsActive)
        {
            RunInVm(() =>
            {
                var stopTask = _dialogue.Stop().AsTask();
                _ = stopTask.Exception;
            });
        }

        if (_dialogueTask is { IsCompleted: true })
        {
            _ = _dialogueTask.Exception;
        }
    }

    private void FinalizeStepAfterVmYield()
    {
        if (_pendingFault is not null)
        {
            var fault = _pendingFault;
            _pendingFault = null;
            CancelAndUnwindDialogue();
            _currentStep = NarrativeStep.Faulted(GetCurrentNodeTitle(), fault);
            return;
        }

        if (_dialogueTask is { IsCompleted: true })
        {
            if (_dialogueTask.IsFaulted)
            {
                var inner = _dialogueTask.Exception?.Flatten().InnerException ?? _dialogueTask.Exception;
                var diag = BuildTaskFaultDiagnostic(inner);
                _currentStep = NarrativeStep.Faulted(GetCurrentNodeTitle(), diag);
                return;
            }

            if (_dialogueTask.IsCanceled)
            {
                if (_currentStep.Kind != NarrativeStepKind.Aborted && _currentStep.Kind != NarrativeStepKind.Faulted)
                {
                    _currentStep = NarrativeStep.Aborted(GetCurrentNodeTitle(), _abortReason);
                }

                return;
            }

            _currentStep = NarrativeStep.Completed(GetCurrentNodeTitle());
        }
    }

    private NarrativeDiagnostic BuildTaskFaultDiagnostic(Exception? exception)
    {
        var nodeTitle = GetCurrentNodeTitle();
        var nodeMeta = GetNodeMetadata(nodeTitle);
        var documentName = nodeMeta?.DocumentName ?? string.Empty;
        var line = nodeMeta?.TitleLine ?? 0;

        if (!string.IsNullOrEmpty(_lastMissingQueryName))
        {
            var missingName = _lastMissingQueryName;
            _lastMissingQueryName = null;
            var queryLoc = nodeMeta?.Queries.FirstOrDefault(
                q => string.Equals(q.QueryName, missingName, StringComparison.Ordinal));

            return new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.RuntimeQueryHandlerMissing,
                $"No host query handler was provided for narrative query '{missingName}' in node '{nodeTitle ?? "<unknown>"}'.",
                queryLoc?.DocumentName ?? documentName,
                queryLoc?.Line ?? line,
                queryLoc?.Column ?? (line > 0 ? 1 : 0),
                nodeTitle);
        }

        var message = string.IsNullOrWhiteSpace(exception?.Message)
            ? "Narrative execution faulted with an unexpected runtime error."
            : exception.Message;

        return new NarrativeDiagnostic(
            NarrativeDiagnosticSeverity.Error,
            NarrativeDiagnosticCodes.RuntimeExecutionError,
            message,
            documentName,
            line,
            line > 0 ? 1 : 0,
            nodeTitle);
    }

    private string? GetCurrentNodeTitle()
    {
        if (_nodeStack.Count > 0)
        {
            return _nodeStack.Peek().NodeTitle;
        }

        if (!string.IsNullOrWhiteSpace(_dialogue.CurrentNode))
        {
            return _dialogue.CurrentNode;
        }

        return _startNodeTitle;
    }

    private NarrativeNodeMetadata? GetNodeMetadata(string? nodeTitle) =>
        nodeTitle is not null && _bundle.TryGetNode(nodeTitle, out var meta) ? meta : null;

    private (string Text, string RawText, string? Speaker, List<NarrativeMarkupAttribute> Attributes, IReadOnlyList<string> Metadata, string NodeTitle, string DocumentName, int SourceLine)
        ParseLineContent(Line line)
    {
        _bundle.StringTable.TryGetValue(line.ID, out var entry);
        var template = entry?.Text ?? string.Empty;
        var expanded = LineParser.ExpandSubstitutions(template, line.Substitutions);
        var parsed = _lineParser.ParseString(expanded, _localeCode, addImplicitCharacterAttribute: true);

        string? speaker = null;
        if (parsed.TryGetAttributeWithName(LineParser.CharacterAttribute, out var charAttr))
        {
            if (charAttr.TryGetProperty(LineParser.CharacterAttributeNameProperty, out string? name))
            {
                speaker = name;
            }

            parsed = parsed.DeleteRange(charAttr);
        }

        var attributes = new List<NarrativeMarkupAttribute>(parsed.Attributes.Count);
        foreach (var attr in parsed.Attributes)
        {
            var props = new Dictionary<string, NarrativeValue>(StringComparer.Ordinal);
            foreach (var (propName, propVal) in attr.Properties)
            {
                props[propName] = ConvertMarkupValue(propVal);
            }

            attributes.Add(new NarrativeMarkupAttribute(attr.Name, attr.Position, attr.Length, props));
        }

        var nodeTitle = !string.IsNullOrWhiteSpace(entry?.NodeTitle)
            ? entry!.NodeTitle
            : GetCurrentNodeTitle() ?? string.Empty;
        var documentName = !string.IsNullOrWhiteSpace(entry?.DocumentName)
            ? entry!.DocumentName
            : GetNodeMetadata(nodeTitle)?.DocumentName ?? string.Empty;
        var sourceLine = entry?.Line ?? 0;
        var metadata = entry?.Metadata ?? [];

        return (parsed.Text, expanded, speaker, attributes, metadata, nodeTitle, documentName, sourceLine);
    }

    private static NarrativeValue ConvertMarkupValue(MarkupValue markupValue) => markupValue.Type switch
    {
        MarkupValueType.Bool => NarrativeValue.FromBool(markupValue.BoolValue),
        MarkupValueType.Integer => NarrativeValue.FromInt(markupValue.IntegerValue),
        MarkupValueType.Float => float.IsFinite(markupValue.FloatValue)
            ? NarrativeValue.FromFloat(markupValue.FloatValue)
            : NarrativeValue.FromFloat(0f),
        _ => NarrativeValue.FromString(markupValue.StringValue ?? string.Empty),
    };

    private ValueTask HandleNodeStartInternal(string node, CancellationToken token)
    {
        _consecutiveZeroWaitNodeTransitions++;
        if (_consecutiveZeroWaitNodeTransitions > MaxConsecutiveZeroWaitNodeTransitions)
        {
            var nodeMeta = GetNodeMetadata(node);
            _pendingFault = new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.InfiniteLoopDetected,
                $"Narrative execution exceeded {MaxConsecutiveZeroWaitNodeTransitions} consecutive node transitions without yielding to the host (possible infinite loop at node '{node}').",
                nodeMeta?.DocumentName ?? string.Empty,
                nodeMeta?.TitleLine ?? 0,
                nodeMeta is not null && nodeMeta.TitleLine > 0 ? 1 : 0,
                node);

            if (!_stopCts.IsCancellationRequested)
            {
                _stopCts.Cancel();
            }

            return ValueTask.FromCanceled(_stopCts.Token);
        }

        _nodeStack.Push(new NodeExecutionFrame(node));
        return ValueTask.CompletedTask;
    }

    private ValueTask HandleNodeCompleteInternal(string node)
    {
        if (_nodeStack.Count > 0 && string.Equals(_nodeStack.Peek().NodeTitle, node, StringComparison.Ordinal))
        {
            _nodeStack.Pop();
        }

        return ValueTask.CompletedTask;
    }

    private ValueTask HandleLineInternal(Line line, CancellationToken token)
    {
        _consecutiveZeroWaitNodeTransitions = 0;
        _lastMissingQueryName = null;

        var parsed = ParseLineContent(line);
        var payload = new NarrativeLinePayload(
            lineId: line.ID,
            text: parsed.Text,
            rawText: parsed.RawText,
            speaker: parsed.Speaker,
            attributes: parsed.Attributes,
            metadata: parsed.Metadata,
            nodeTitle: parsed.NodeTitle,
            documentName: parsed.DocumentName,
            sourceLine: parsed.SourceLine);

        _currentStep = NarrativeStep.ForLine(GetCurrentNodeTitle(), payload, _isSkipMode);

        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        _pendingLineTcs = tcs;
        _pendingCancelRegistration = token.Register(static state => ((TaskCompletionSource)state!).TrySetCanceled(), tcs);
        return new ValueTask(tcs.Task);
    }

    private ValueTask<int> HandleOptionsInternal(OptionSet options, CancellationToken token)
    {
        var allOptions = new List<NarrativeOption>(options.Options.Length);
        var availableOptions = new List<NarrativeOption>(options.Options.Length);

        foreach (var opt in options.Options)
        {
            var parsed = ParseLineContent(opt.Line);
            var availableIndex = opt.IsAvailable ? availableOptions.Count : -1;
            var model = new NarrativeOption(
                optionIndex: availableIndex,
                optionId: opt.ID,
                lineId: opt.Line.ID,
                text: parsed.Text,
                rawText: parsed.RawText,
                speaker: parsed.Speaker,
                attributes: parsed.Attributes,
                metadata: parsed.Metadata,
                isAvailable: opt.IsAvailable);

            allOptions.Add(model);
            if (opt.IsAvailable)
            {
                availableOptions.Add(model);
            }
        }

        if (availableOptions.Count == 0)
        {
            return new ValueTask<int>(Dialogue.NoOptionSelected);
        }

        _consecutiveZeroWaitNodeTransitions = 0;
        _lastMissingQueryName = null;
        _currentStep = NarrativeStep.ForOptions(GetCurrentNodeTitle(), availableOptions, allOptions, _isSkipMode);

        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.None);
        _pendingOptionTcs = tcs;
        _pendingCancelRegistration = token.Register(static state => ((TaskCompletionSource<int>)state!).TrySetCanceled(), tcs);
        return new ValueTask<int>(tcs.Task);
    }

    private ValueTask HandleCommandInternal(Command command, CancellationToken token)
    {
        _consecutiveZeroWaitNodeTransitions = 0;
        _lastMissingQueryName = null;

        var nodeTitle = GetCurrentNodeTitle() ?? string.Empty;
        var nodeMeta = GetNodeMetadata(nodeTitle);
        var cursor = _nodeStack.Count > 0 ? _nodeStack.Peek().CommandCursor : 0;

        var nextToken = new NarrativeCommandToken(_nextCommandToken + 1);
        var resolution = NarrativeRuntimeCommandParser.Resolve(
            rawCommandText: command.Text,
            receiptToken: nextToken,
            isSkipMode: _isSkipMode,
            nodeTitle: nodeTitle,
            nodeMetadata: nodeMeta,
            nodeCommandCursor: ref cursor,
            schema: _schema,
            variableStorage: _variableStore);

        if (_nodeStack.Count > 0)
        {
            _nodeStack.Peek().CommandCursor = cursor;
        }

        if (resolution.ErrorDiagnostic is not null || resolution.Payload is null)
        {
            _pendingFault = resolution.ErrorDiagnostic
                ?? new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    $"Failed to resolve narrative command '{command.Text}'.",
                    nodeMeta?.DocumentName ?? string.Empty,
                    nodeMeta?.BodyStartLine ?? 0,
                    nodeMeta is not null && nodeMeta.BodyStartLine > 0 ? 1 : 0,
                    nodeTitle);

            if (!_stopCts.IsCancellationRequested)
            {
                _stopCts.Cancel();
            }

            return ValueTask.FromCanceled(_stopCts.Token);
        }

        _nextCommandToken = nextToken.Value;
        _currentStep = NarrativeStep.ForCommand(nodeTitle, resolution.Payload, _isSkipMode);

        var tcs = new TaskCompletionSource(TaskCreationOptions.None);
        _pendingCommandTcs = tcs;
        _pendingCancelRegistration = token.Register(static state => ((TaskCompletionSource)state!).TrySetCanceled(), tcs);
        return new ValueTask(tcs.Task);
    }

    private bool CanCallFunctionInternal(string functionName)
    {
        if (string.IsNullOrEmpty(functionName))
        {
            return false;
        }

        if (_queryHandlers.ContainsKey(functionName))
        {
            return true;
        }

        if (!StandardLibrary.TryGetFunction(functionName, out _))
        {
            _lastMissingQueryName = functionName;
        }

        return false;
    }

    private ValueTask<IConvertible> InvokeFunctionInternal(
        string functionName,
        IConvertible[] parameters,
        CancellationToken token)
    {
        var nodeTitle = GetCurrentNodeTitle();
        var nodeMeta = GetNodeMetadata(nodeTitle);
        var queryLoc = nodeMeta?.Queries.FirstOrDefault(
            q => string.Equals(q.QueryName, functionName, StringComparison.Ordinal));
        var docName = queryLoc?.DocumentName ?? nodeMeta?.DocumentName ?? string.Empty;
        var line = queryLoc?.Line ?? nodeMeta?.TitleLine ?? 0;
        var col = queryLoc?.Column ?? (line > 0 ? 1 : 0);

        if (!_queryHandlers.TryGetValue(functionName, out var handler))
        {
            _pendingFault = new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.RuntimeQueryHandlerMissing,
                $"No host query handler was provided for narrative query '{functionName}' in node '{nodeTitle ?? "<unknown>"}'.",
                docName,
                line,
                col,
                nodeTitle);

            if (!_stopCts.IsCancellationRequested)
            {
                _stopCts.Cancel();
            }

            return ValueTask.FromCanceled<IConvertible>(_stopCts.Token);
        }

        var rawParams = parameters ?? [];
        var typedArgs = new NarrativeValue[rawParams.Length];

        if (_schema is not null && _schema.TryGetQuery(functionName, out var querySchema))
        {
            if (rawParams.Length != querySchema.Parameters.Count)
            {
                _pendingFault = new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeQueryFailed,
                    $"Query '{functionName}' expects {querySchema.Parameters.Count} argument(s), but received {rawParams.Length} at runtime.",
                    docName,
                    line,
                    col,
                    nodeTitle);

                if (!_stopCts.IsCancellationRequested)
                {
                    _stopCts.Cancel();
                }

                return ValueTask.FromCanceled<IConvertible>(_stopCts.Token);
            }

            for (var i = 0; i < querySchema.Parameters.Count; i++)
            {
                var paramSpec = querySchema.Parameters[i];
                if (!NarrativeValue.TryFromYarnValue(rawParams[i], paramSpec.Type, out var converted))
                {
                    var code = paramSpec.Type.IsReferenceDomain
                        ? NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved
                        : NarrativeDiagnosticCodes.RuntimeQueryFailed;
                    _pendingFault = new NarrativeDiagnostic(
                        NarrativeDiagnosticSeverity.Error,
                        code,
                        $"Query '{functionName}' parameter '{paramSpec.Name}' received invalid runtime value for expected type '{paramSpec.Type}'.",
                        docName,
                        line,
                        col,
                        nodeTitle);

                    if (!_stopCts.IsCancellationRequested)
                    {
                        _stopCts.Cancel();
                    }

                    return ValueTask.FromCanceled<IConvertible>(_stopCts.Token);
                }

                typedArgs[i] = converted;
            }
        }
        else
        {
            for (var i = 0; i < rawParams.Length; i++)
            {
                typedArgs[i] = NarrativeValue.FromYarnValueInferred(rawParams[i]);
            }
        }

        NarrativeValue result;
        try
        {
            result = handler(typedArgs);
        }
        catch (Exception ex)
        {
            _pendingFault = new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.RuntimeQueryFailed,
                $"Host query handler '{functionName}' threw {ex.GetType().Name}: {ex.Message}",
                docName,
                line,
                col,
                nodeTitle);

            if (!_stopCts.IsCancellationRequested)
            {
                _stopCts.Cancel();
            }

            return ValueTask.FromCanceled<IConvertible>(_stopCts.Token);
        }

        if (!result.IsValid)
        {
            _pendingFault = new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.RuntimeQueryFailed,
                $"Host query handler '{functionName}' returned an invalid NarrativeValue.",
                docName,
                line,
                col,
                nodeTitle);

            if (!_stopCts.IsCancellationRequested)
            {
                _stopCts.Cancel();
            }

            return ValueTask.FromCanceled<IConvertible>(_stopCts.Token);
        }

        if (_schema is not null && _schema.TryGetQuery(functionName, out var expectedQuery))
        {
            var expectedReturnType = NarrativeValueType.FromScalar(expectedQuery.ReturnType);
            if (!result.ValueType.IsAssignableTo(expectedReturnType))
            {
                _pendingFault = new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeQueryFailed,
                    $"Host query handler '{functionName}' returned '{result.ValueType}', which is incompatible with declared return type '{expectedReturnType}'.",
                    docName,
                    line,
                    col,
                    nodeTitle);

                if (!_stopCts.IsCancellationRequested)
                {
                    _stopCts.Cancel();
                }

                return ValueTask.FromCanceled<IConvertible>(_stopCts.Token);
            }
        }

        _lastMissingQueryName = null;
        return ValueTask.FromResult(result.ToYarnValue());
    }

    private sealed class StepperResponder(NarrativeStepper owner) : IDialogueResponder
    {
        public bool CanCallFunction(string functionName) => owner.CanCallFunctionInternal(functionName);

        public ValueTask<IConvertible> InvokeFunction(
            string functionName,
            IConvertible[] parameters,
            CancellationToken token) =>
            owner.InvokeFunctionInternal(functionName, parameters, token);

        public ValueTask HandleLine(Line line, CancellationToken token) =>
            owner.HandleLineInternal(line, token);

        public ValueTask<int> HandleOptions(OptionSet options, CancellationToken token) =>
            owner.HandleOptionsInternal(options, token);

        public ValueTask HandleCommand(Command command, CancellationToken token) =>
            owner.HandleCommandInternal(command, token);

        public ValueTask HandleNodeStart(string node, CancellationToken token) =>
            owner.HandleNodeStartInternal(node, token);

        public ValueTask HandleNodeComplete(string node, CancellationToken token) =>
            owner.HandleNodeCompleteInternal(node);

        public ValueTask HandleDialogueComplete() => ValueTask.CompletedTask;

        public ValueTask PrepareForLines(List<string> lineIDs, CancellationToken token) =>
            ValueTask.CompletedTask;
    }
}
