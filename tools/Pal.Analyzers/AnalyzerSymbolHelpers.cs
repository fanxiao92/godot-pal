using System;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Pal.Analyzers;

/// <summary>Shared namespace, symbol, and syntax helpers used across Pal.Analyzers diagnostics.</summary>
internal static class AnalyzerSymbolHelpers
{
    public static bool IsInNamespace(string candidate, string root) =>
        string.Equals(candidate, root, StringComparison.Ordinal)
        || (candidate.Length > root.Length
            && candidate.StartsWith(root, StringComparison.Ordinal)
            && candidate[root.Length] == '.');

    public static bool IsGameViewNamespace(string ns, out string viewRoot)
    {
        if (IsInNamespace(ns, "Pal.Game.Dialogue")) { viewRoot = "Pal.Game.Dialogue"; return true; }
        if (IsInNamespace(ns, "Pal.Game.Battle")) { viewRoot = "Pal.Game.Battle"; return true; }
        if (IsInNamespace(ns, "Pal.Game.UI")) { viewRoot = "Pal.Game.UI"; return true; }
        if (IsInNamespace(ns, "Pal.Game.Cutscene")) { viewRoot = "Pal.Game.Cutscene"; return true; }
        if (IsInNamespace(ns, "Pal.Game.Audio")) { viewRoot = "Pal.Game.Audio"; return true; }
        viewRoot = string.Empty;
        return false;
    }

    public static string GetEnclosingNamespace(SyntaxNode node)
    {
        var decl = node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>();
        if (decl is not null) return decl.Name.ToString();

        SyntaxNode root = node.SyntaxTree.GetRoot();
        var fileScoped = root.DescendantNodes().OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault();
        if (fileScoped is not null) return fileScoped.Name.ToString();

        var firstNs = root.DescendantNodes().OfType<NamespaceDeclarationSyntax>().FirstOrDefault();
        return firstNs?.Name.ToString() ?? string.Empty;
    }

    public static bool IsSkippedTypeReferenceNode(SyntaxNode node)
    {
        if (node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>() is { Name: var nsName } && nsName.Contains(node))
            return true;

        // Avoid double-reporting on the right side of a QualifiedName already inspected
        if (node is IdentifierNameSyntax && node.Parent is QualifiedNameSyntax qn && qn.Right == node)
            return true;

        return false;
    }

    public static string? GetUsingTargetNamespace(
        UsingDirectiveSyntax usingDirective,
        SemanticModel semanticModel,
        CancellationToken cancellationToken)
    {
        if (usingDirective.Name is null) return null;

        SymbolInfo info = semanticModel.GetSymbolInfo(usingDirective.Name, cancellationToken);
        return info.Symbol switch
        {
            INamespaceSymbol ns => ns.ToDisplayString(),
            INamedTypeSymbol t => t.ContainingNamespace?.ToDisplayString(),
            _ => usingDirective.Name.ToString(),
        };
    }

    public static INamedTypeSymbol? GetReferencedType(ISymbol? symbol) => symbol switch
    {
        INamedTypeSymbol t => t,
        IMethodSymbol m => m.ContainingType,
        IPropertySymbol p => p.ContainingType,
        IFieldSymbol f => f.ContainingType,
        _ => null,
    };

    public static string? GetReferencedNamespace(ISymbol? symbol) =>
        GetReferencedType(symbol)?.ContainingNamespace?.ToDisplayString();

    public static bool DerivesFromType(ITypeSymbol? type, string fullTypeName, bool includeSelf = true)
    {
        if (type is null) return false;

        for (ITypeSymbol? current = includeSelf ? type : type.BaseType; current is not null; current = current.BaseType)
        {
            if (string.Equals(current.ToDisplayString(), fullTypeName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }
}
