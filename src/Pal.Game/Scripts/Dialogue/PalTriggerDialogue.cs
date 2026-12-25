using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Game.Resources;
using Pal.Game.Profiles;
using Pal.Core.State;
using Pal.Core.Dialogue;
using Pal.Core.Battle;
using Pal.Core.Events;

namespace Pal.Game.Dialogue;

/// <summary>Modern event I/O and display receipts. PalDialogueDisplay alone advances each display.</summary>
public partial class PalTriggerDialogue : Node
{
    private PalDialogueDisplay? _display;
    private TriggerEventCollection? _events;
    private DialogueLanguagePackage? _language;
    private PalSceneData? _scene;
    private PalDialogueFont? _font;
    private PalDialogueIndexedImage[] _prompts = [];
    private readonly Dictionary<int, PalDialogueIndexedImage> _portraits = new();
    private Color[] _palette = [];
    private string _directory = "";
    public TriggerScriptSession? Session { get; private set; }

    public void Initialize(PalDialogueDisplay display, string indexPath, string dialogueDirectory,
        Color[] currentScenePalette, PalSceneData scene, string language = "zh-Hans")
    {
        if (_display is not null) throw new InvalidOperationException("Trigger dialogue is already initialized.");
        if (display.Session is { Current.Phase: not DialogueDisplayPhase.Completed })
            throw new InvalidOperationException("The display is already in use.");
        if (language is not ("zh-Hans" or "en")) throw new InvalidDataException($"Unsupported dialogue language: {language}");
        ArgumentNullException.ThrowIfNull(scene);
        if (currentScenePalette.Length != 256) throw new InvalidDataException("Trigger dialogue requires the active 256-color scene palette.");
        _directory = dialogueDirectory.TrimEnd('/');
        var events = TriggerEventLoader.Load(indexPath.Replace('\\', '/'));
        var nativeLanguage = Load<PalDialogueLanguage>($"Language.{language}.res");
        if (nativeLanguage.Language != language) throw new InvalidDataException($"{nativeLanguage.ResourcePath}: selected language identity differs from {language}.");
        DialogueLanguagePackage package;
        try { package = nativeLanguage.ToCorePackage(); }
        catch (InvalidDataException error) { throw new InvalidDataException($"{nativeLanguage.ResourcePath}: {error.Message}", error); }
        var font = Load<PalDialogueFont>("Font.res");
        var prompts = Enumerable.Range(0, 3).Select(frame => Load<PalDialogueIndexedImage>($"Prompt-{frame:D2}.res")).ToArray();
        foreach (var prompt in prompts)
        {
            try { prompt.Validate(); }
            catch (InvalidDataException error) { throw new InvalidDataException($"{prompt.ResourcePath}: {error.Message}", error); }
        }
        _events = events;
        _language = package;
        _font = font;
        _prompts = prompts;
        _palette = currentScenePalette.ToArray();
        _scene = scene;
        Session = new TriggerScriptSession(events, package);
        _display = display;
        _display.UpdateCompleted += OnDisplayUpdated;
    }

    /// <summary>Transfers a throwaway executor and its owned native lifetime to StartCall.
    /// The factory must release its own allocations if construction fails before transfer.</summary>
    public Func<(TriggerScriptSession Session, IDisposable Lifetime)>? PreviewSessionFactory { get; set; }

    public bool AcknowledgeBattle(Guid requestId, BattleResult? completion)
    {
        if (Session is null || !Session.AcknowledgeBattle(requestId, completion)) return false;
        BindPendingDisplay();
        return true;
    }

    /// <summary>Receipts the host's closed shop menu (script.c 0x0026/0x0027); the resumed call
    /// may park on a new display, which is bound immediately.</summary>
    public bool AcknowledgeShop(Guid requestId)
    {
        if (Session is null || !Session.AcknowledgeShop(requestId)) return false;
        BindPendingDisplay();
        return true;
    }

    /// <summary>Receipts a completed host transition/0x0092 MagicCastSegment performance
    /// (TriggerScriptSession.AcknowledgeTransition -> ActiveBattle.MarkFightersUpdated).</summary>
    public bool AcknowledgeTransition(Guid requestId)
    {
        if (Session is null || !Session.AcknowledgeTransition(requestId)) return false;
        BindPendingDisplay();
        return true;
    }

    public void Start(string fileId, string entryId, int caller) => StartCall(fileId, entryId, caller, null);

    public void Start(string fileId, string entryId, int caller, Guid sourceRequestId)
    {
        if (sourceRequestId == Guid.Empty) throw new ArgumentException("A source request ID must be nonempty.", nameof(sourceRequestId));
        StartCall(fileId, entryId, caller, sourceRequestId);
    }

    private void StartCall(string fileId, string entryId, int caller, Guid? sourceRequestId)
    {
        if (Session is null || _events is null || _language is null || _display is null)
            throw new InvalidOperationException("Initialize trigger dialogue before starting an entry.");
        if (Session.BlocksSceneUpdates) throw new InvalidOperationException("A trigger call is already active.");
        if (_display.Session is { Current.Phase: not DialogueDisplayPhase.Completed })
            throw new InvalidOperationException("The display is already in use.");
        TriggerEventEntry entry = _events.GetEntry(fileId, entryId);
        ValidateOwner(entry);
        var requirements = Session.GetCurrentEntryRequirements(fileId, entryId, caller);
        var stagedPortraits = ValidateResources(entry, requirements);
        if (sourceRequestId is { } origin) Session.Start(fileId, entryId, caller, origin);
        else Session.Start(fileId, entryId, caller);
        foreach (var pair in stagedPortraits) _portraits.Add(pair.Key, pair.Value);
        BindPendingDisplay();
    }

    private Dictionary<int, PalDialogueIndexedImage> ValidateResources(TriggerEventEntry entry, TriggerEntryRequirements requirements)
    {
        var stagedPortraits = new Dictionary<int, PalDialogueIndexedImage>();
        foreach (int id in requirements.PortraitIds)
        {
            if (id == 0) continue;
            if (!_portraits.TryGetValue(id, out var portrait))
            {
                portrait = Load<PalDialogueIndexedImage>($"Portrait-{id:D3}.res");
                stagedPortraits.Add(id, portrait);
            }
            try { portrait.Validate(); }
            catch (InvalidDataException error) { throw new InvalidDataException($"{portrait.ResourcePath}: {error.Message}", error); }
        }
        foreach (var display in requirements.DisplayBlocks)
        {
            try { PalDialogueDisplay.ValidateContent(display.Content, Session!.Context.Color, _font!, null, _prompts, _palette); }
            catch (InvalidDataException error) { throw new InvalidDataException($"{display.MessageReferences[0].Position}: {error.Message}", error); }
        }
        return stagedPortraits;
    }

    private (TriggerScriptSession Session, IDisposable? Lifetime) CreatePreviewSession()
    {
        if (PreviewSessionFactory is { } factory) return factory();
        return (new TriggerScriptSession(_events!, _language!, Session!.Context.Color), null);
    }

    private void ValidateOwner(TriggerEventEntry entry)
    {
        int? sourceEntry = entry.OwnerType switch
        {
            "eventObject" when entry.Slot == "wTriggerScript" => _scene!.Objects.SingleOrDefault(obj => obj.Id == entry.OwnerId)?.WTriggerScript,
            "scene" when entry.OwnerId == _scene!.SceneId && entry.Slot == "wScriptOnEnter" => _scene.WScriptOnEnter,
            "scene" when entry.OwnerId == _scene!.SceneId && entry.Slot == "wScriptOnTeleport" => _scene.WScriptOnTeleport,
            _ => null
        };
        if (sourceEntry != entry.SourceAddress)
            throw new InvalidDataException($"{entry.FileId}.json entry {entry.Id} @{entry.SourceAddress:X4}: owner {entry.OwnerType}:{entry.OwnerId}/{entry.Slot} does not match the bound native scene.");
    }

    private PalDialogueIndexedImage? Portrait(TriggerDialogueRequest request)
    {
        int id = request.Context.PortraitId;
        if (id == 0) return null;
        if (!_portraits.TryGetValue(id, out var portrait))
        {
            portrait = Load<PalDialogueIndexedImage>($"Portrait-{id:D3}.res");
            _portraits.Add(id, portrait);
        }
        return portrait;
    }

    private void ValidateRequest(TriggerDialogueRequest request)
    {
        try { PalDialogueDisplay.ValidateContent(request.Content, request.Context.Color, _font!, Portrait(request), _prompts, _palette, request.Context.Box); }
        catch (InvalidDataException error) { throw RequestError(request, error); }
    }

    /// <summary>Host hook after advancing a world-wired call (transition/wait/movement
    /// acknowledgements): bind the display the call newly parked on.</summary>
    public void BindPendingDisplays() => BindPendingDisplay();

    private void BindPendingDisplay()
    {
        while (Session!.PendingDisplay is { } request)
        {
            try { _display!.Start(request, _font!, Portrait(request), _prompts, _palette); }
            catch (InvalidDataException error) { throw RequestError(request, error); }
            // A completed display can still carry a required restoration effect. Apply it
            // synchronously, then receipt it without input, time or an extra engine frame.
            if (request.Display.Current.Phase != DialogueDisplayPhase.Completed) return;
            Session.AcknowledgeDisplay(request.Id);
        }
    }

    private static InvalidDataException RequestError(TriggerDialogueRequest request, InvalidDataException error) =>
        new($"{request.MessageReferences[0].Position}: {error.Message}", error);

    private void OnDisplayUpdated()
    {
        if (Session?.PendingDisplay is not { } request || request.Display.Current.Phase != DialogueDisplayPhase.Completed) return;
        // Called after the display's real _Process has applied completion/palette restoration.
        // Binding a new request here does not forward this update's input or elapsed time.
        if (Session.AcknowledgeDisplay(request.Id)) BindPendingDisplay();
    }

    private T Load<T>(string name) where T : Resource
    {
        string path = _directory + "/" + name;
        if (!NativeContentDependencies.HasDomainResourceForLoad(path))
        {
            string location = path.StartsWith("res://", StringComparison.Ordinal) || path.StartsWith("user://", StringComparison.Ordinal)
                ? path : name;
            throw new InvalidDataException(NativeContentDependencies.WithRebuildHint($"Missing native dialogue resource: {location}."));
        }
        T resource = ResourceLoader.Load<T>(path, cacheMode: ResourceLoader.CacheMode.IgnoreDeep) ?? throw new InvalidDataException($"Invalid native dialogue resource: {path}");
        string identity = resource switch
        {
            PalDialogueLanguage value => value.SourceIdentity,
            PalDialogueFont value => value.SourceIdentity,
            PalDialogueIndexedImage value => value.SourceIdentity,
            _ => ""
        };
        if (string.IsNullOrWhiteSpace(identity)) throw new InvalidDataException($"{path}: missing source identity.");
        return resource;
    }

    public override void _ExitTree()
    {
        if (_display is not null) _display.UpdateCompleted -= OnDisplayUpdated;
        _display = null; Session = null; _events = null; _language = null;
        _font = null; _scene = null; _prompts = []; _portraits.Clear(); _palette = [];
        PreviewSessionFactory = null;
    }
}
