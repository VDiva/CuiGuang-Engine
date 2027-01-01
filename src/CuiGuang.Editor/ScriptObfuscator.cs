using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CuiGuang.Editor;

// Run on bound project source only. Never change a wire name, JSON string, project file or plugin.
// The subsequent ECS pass must see the final identifiers when it emits field names as strings.
internal static class ScriptObfuscator
{
    // Some C# calls have no explicit identifier at the use site (foreach, await, queries, etc.).
    static readonly HashSet<string> PatternNames = new(StringComparer.Ordinal)
    {
        "Add", "AddRange", "Clone", "Deconstruct", "Dispose", "DisposeAsync", "GetEnumerator", "GetAsyncEnumerator",
        "GetAwaiter", "GetResult", "MoveNext", "MoveNextAsync", "OnCompleted", "UnsafeOnCompleted",
        "Select", "SelectMany", "Where", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending",
        "Cast", "GroupBy", "Join", "GroupJoin", "AppendLiteral", "AppendFormatted", "GetPinnableReference",
        "Slice", "PrintMembers", "ToString", "Equals", "GetHashCode", "Finalize", "OnEnable"
    };

    static bool Protected(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            string? name = attribute.AttributeClass?.ToDisplayString();
            if (name == "System.Reflection.ObfuscationAttribute" &&
                !attribute.NamedArguments.Any(p => p.Key == "Exclude" && p.Value.Value is false)) return true;
            if (name is "System.SerializableAttribute" or "System.Runtime.Serialization.DataContractAttribute" or
                "System.Runtime.InteropServices.StructLayoutAttribute" ||
                name?.StartsWith("System.Text.Json.Serialization.",StringComparison.Ordinal) == true ||
                name?.StartsWith("Newtonsoft.Json.",StringComparison.Ordinal) == true) return true;
        }
        return false;
    }

    static bool Candidate(ISymbol symbol, INamedTypeSymbol? behaviour)
    {
        if (symbol.DeclaredAccessibility != Microsoft.CodeAnalysis.Accessibility.Private || symbol.IsImplicitlyDeclared ||
            symbol.GetAttributes().Length != 0 || symbol.ContainingType is not { } owner ||
            owner.TypeKind is not (TypeKind.Class or TypeKind.Struct) ||
            symbol.Name.StartsWith("__cgnet_",StringComparison.Ordinal)) return false;
        for (var type = owner; type != null; type = type.ContainingType)
            if (Protected(type)) return false;

        if (symbol is IFieldSymbol field)
        {
            // NetworkScript includes unannotated SyncList fields in its protocol signature.
            return !field.IsFixedSizeBuffer && field.AssociatedSymbol == null &&
                field.Type is not INamedTypeSymbol { Name: "SyncList", Arity: 1 };
        }
        if (symbol is not IMethodSymbol { MethodKind: MethodKind.Ordinary } method ||
            method.IsExtern || method.IsOverride || method.IsVirtual || method.IsAbstract ||
            method.IsExtensionMethod || method.IsPartialDefinition || method.PartialDefinitionPart != null ||
            method.ExplicitInterfaceImplementations.Length != 0 || owner.GetMembers(method.Name).Length != 1 ||
            PatternNames.Contains(method.Name) || method.Name.StartsWith("ShouldSerialize",StringComparison.Ordinal))
            return false;
        if (!method.IsStatic)
        {
            for (var type = owner; type != null; type = type.BaseType)
            {
                if (!SymbolEqualityComparer.Default.Equals(type,behaviour)) continue;
                // Animation events may dispatch any zero-argument method by name, even private ones.
                if (method.Parameters.Length == 0 || method.Name.StartsWith("OnCollision",StringComparison.Ordinal) ||
                    method.Name.StartsWith("OnTrigger",StringComparison.Ordinal)) return false;
                break;
            }
        }
        return true;
    }

    static bool InferredName(SimpleNameSyntax name)
    {
        SyntaxNode expression = name;
        if (name.Parent is MemberAccessExpressionSyntax access && access.Name == name) expression = access;
        return expression.Parent is AnonymousObjectMemberDeclaratorSyntax { NameEquals: null }
            or ArgumentSyntax { NameColon: null, Parent: TupleExpressionSyntax };
    }

    static void PreserveCallerInfo(SemanticModel model, BaseArgumentListSyntax arguments, HashSet<string> keep)
    {
        // Renaming the caller or the text of an argument would change these compiler-generated strings.
        var parameters = model.GetSymbolInfo(arguments.Parent!).Symbol switch
        {
            IMethodSymbol method => method.Parameters,
            IPropertySymbol property => property.Parameters,
            _ => default
        };
        if (parameters.IsDefaultOrEmpty) return;
        foreach (var parameter in parameters)
        {
            if (!parameter.IsOptional) continue;
            foreach (var attribute in parameter.GetAttributes())
                switch (attribute.AttributeClass?.ToDisplayString())
                {
                    case "System.Runtime.CompilerServices.CallerMemberNameAttribute":
                        foreach (var caller in arguments.Ancestors().OfType<MethodDeclarationSyntax>())
                            keep.Add(caller.Identifier.ValueText);
                        foreach (var field in arguments.Ancestors().OfType<VariableDeclaratorSyntax>())
                            if (field.Parent?.Parent is FieldDeclarationSyntax) keep.Add(field.Identifier.ValueText);
                        break;
                    case "System.Runtime.CompilerServices.CallerArgumentExpressionAttribute":
                        foreach (var name in arguments.DescendantNodes().OfType<SimpleNameSyntax>())
                            keep.Add(name.Identifier.ValueText);
                        break;
                }
        }
    }

    internal static CSharpCompilation Rewrite(CSharpCompilation input, IDictionary<string,string> map)
    {
        if (Protected(input.Assembly) || Protected(input.SourceModule)) return input;
        var behaviour = input.GetTypeByMetadataName("CuiGuang.Behaviour");
        var trees = input.SyntaxTrees.Select(tree => (Root:tree.GetRoot(),Model:input.GetSemanticModel(tree))).ToArray();
        var candidates = new Dictionary<ISymbol,List<SyntaxToken>>(SymbolEqualityComparer.Default);
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (root,model) in trees)
        {
            foreach (var token in root.DescendantTokens())
                if (token.IsKind(SyntaxKind.IdentifierToken)) identifiers.Add(token.ValueText);
            foreach (var node in root.DescendantNodes())
            {
                switch (node)
                {
                    case MethodDeclarationSyntax method when model.GetDeclaredSymbol(method) is { } m && Candidate(m,behaviour):
                        candidates.Add(m,[method.Identifier]);
                        break;
                    case VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax } field
                        when model.GetDeclaredSymbol(field) is IFieldSymbol f && Candidate(f,behaviour):
                        candidates.Add(f,[field.Identifier]);
                        break;
                    case BaseArgumentListSyntax arguments:
                        PreserveCallerInfo(model,arguments,keep);
                        break;
                    case ExpressionSyntax expression when expression is LiteralExpressionSyntax or InterpolatedStringExpressionSyntax
                        or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression }
                        or InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } }:
                        // Reflection, Invoke, nameof and constant concatenations keep their original spelling.
                        if (model.GetConstantValue(expression).Value is string text) keep.Add(text);
                        break;
                }
            }
        }

        var names = candidates.Keys.Select(s=>s.Name).ToHashSet(StringComparer.Ordinal);
        if (names.Count == 0) return input;
        foreach (var (root,model) in trees)
            foreach (var reference in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                string name = reference.Identifier.ValueText;
                if (!names.Contains(name) || keep.Contains(name)) continue;
                var symbol = model.GetSymbolInfo(reference).Symbol;
                // Unbound dynamic calls and inferred object/tuple names are observable contracts.
                if (symbol == null || InferredName(reference)) { keep.Add(name); continue; }
                if (candidates.TryGetValue(symbol.OriginalDefinition,out var uses)) uses.Add(reference.Identifier);
            }

        var replacements = new Dictionary<SyntaxToken,string>();
        foreach (var (symbol,uses) in candidates)
        {
            if (keep.Contains(symbol.Name) || symbol.GetDocumentationCommentId() is not { } id) continue;
            // Stable per declaration, independent of project location and per-build encryption salts.
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(id));
            var alias = "_cg" + Convert.ToHexStringLower(hash.AsSpan(0,6));
            while (keep.Contains(alias) || !identifiers.Add(alias)) alias += "_";
            map.Add(alias,id);
            foreach (var use in uses) replacements.Add(use,alias);
        }

        var result = input;
        foreach (var group in replacements.Keys.GroupBy(token=>token.SyntaxTree!))
        {
            var tree = group.Key;
            var root = tree.GetRoot().ReplaceTokens(group,(token,_) =>
                SyntaxFactory.Identifier(replacements[token]).WithTriviaFrom(token));
            result = result.ReplaceSyntaxTree(tree,tree.WithRootAndOptions(root,tree.Options));
        }
        return result;
    }
}
