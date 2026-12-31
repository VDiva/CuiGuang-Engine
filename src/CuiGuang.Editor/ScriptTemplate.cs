using System.IO;
using Microsoft.CodeAnalysis.CSharp;

namespace CuiGuang.Editor;

internal static class ScriptTemplate
{
    public static void ValidateName(string name, bool uiBindings = false)
    {
        if (!SyntaxFacts.IsValidIdentifier(name) || SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ||
            name is "Behaviour" or "CuiGuang")
            throw new InvalidDataException("请输入有效的 C# 类名，例如 PlayerController，无需输入扩展名。");
        if (!uiBindings && name is "Start" or "Update")
            throw new InvalidDataException($"类名不能与模板中的 {name} 方法同名。");
    }

    public static string Source(string name) => $$"""
        using CuiGuang;

        public class {{name}} : Behaviour
        {
            void Start()
            {
            }

            void Update()
            {
            }
        }

        """;
}
