using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace CuiGuang.Editor;

// Lower a closed set of bound operations into a separate value-only struct per frame
// method. Never paste user statements into a worker or assume a method is pure by name.
sealed class BehaviourCompiler(IAssemblySymbol core, IAssemblySymbol system)
{
    readonly StringBuilder attributes = new(), types = new();
    int count;
    static bool Same(ISymbol? x, ISymbol? y) => x != null && SymbolEqualityComparer.Default.Equals(x, y);
    static string Quote(string text) => SyntaxFactory.Literal(text).Text;
    static string Full(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    public void TryCompile(SemanticModel model, MethodDeclarationSyntax syntax)
    {
        if (model.GetDeclaredSymbol(syntax) is not { MethodKind: MethodKind.Ordinary, ReturnsVoid: true } method ||
            method.IsStatic || method.IsVirtual || method.IsOverride || method.IsAsync || method.IsGenericMethod ||
            method.IsVararg || method.PartialDefinitionPart != null || method.ContainingType is not
            { TypeKind: TypeKind.Class, ContainingType: null, IsFileLocal: false, IsGenericType: false } owner) return;
        var behaviour = core.GetTypeByMetadataName("CuiGuang.Behaviour");
        var parent = owner.BaseType;
        while (parent != null && !Same(parent, behaviour)) parent = parent.BaseType;
        if (parent == null || syntax.DescendantNodes().Any(n => n is CheckedStatementSyntax or CheckedExpressionSyntax)) return;
        var body = (SyntaxNode?)syntax.Body ?? syntax.ExpressionBody?.Expression;
        if (body == null || model.GetOperation(body) is not { } operation) return;
        var kernel = new Kernel(owner, core, system);
        string row = "__CGBehaviourRow" + count;
        try
        {
            if (kernel.Emit(row, operation) is not { } code) return;
            attributes.Append("[assembly: global::CuiGuang.Core.BehaviourKernelAttribute(typeof(")
                .Append(Full(owner)).Append("), ").Append(Quote(method.Name)).Append(", typeof(global::").Append(row).Append(')');
            foreach (var call in kernel.Calls) attributes.Append(", ").Append(Quote(call));
            attributes.AppendLine(")]");
            types.AppendLine(code);
            count++;
        }
        catch (Unsupported) { } // Keep the original managed callback, including its diagnostics.
    }

    public CSharpCompilation AddTo(CSharpCompilation original)
    {
        if (count == 0) return original;
        var tree = CSharpSyntaxTree.ParseText(attributes.ToString() + types, path: "CuiGuang.Behaviour.g.cs", encoding: Encoding.UTF8);
        var generated = original.AddSyntaxTrees(tree);
        return generated.GetSemanticModel(tree).GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error)
            ? original : generated;
    }

    sealed class Unsupported : Exception;
    sealed class Kernel(INamedTypeSymbol owner, IAssemblySymbol core, IAssemblySymbol system)
    {
        public readonly List<string> Calls = [];
        readonly Dictionary<ILocalSymbol, string> locals = new(SymbolEqualityComparer.Default);
        readonly Dictionary<(string Source, string Member), Column> columns = [];
        sealed class Column(string name, string type)
        {
            public readonly string Name = name, Type = type;
            public bool Write;
        }
        bool writes;
        public string? Emit(string row, IOperation operation)
        {
            var body = Statement(operation, true);
            if (!writes || columns.Count == 0 || columns.Count > 64) return null;
            var source = new StringBuilder("internal struct ").Append(row).AppendLine(" : global::CuiGuang.Core.IBehaviourKernel {");
            foreach (var ((field, member), column) in columns)
            {
                source.Append("[global::CuiGuang.Core.BehaviourColumnAttribute(").Append(Quote(field)).Append(", ")
                    .Append(Quote(member)).Append(column.Write ? ", true)] " : ", false)] ")
                    .Append("public ").Append(column.Type).Append(' ').Append(column.Name).AppendLine(";");
            }
            return source.AppendLine("public global::CuiGuang.Core.BehaviourCommand Execute() {")
                .AppendLine(body).AppendLine("return default; } }").ToString();
        }

        bool Engine(ITypeSymbol? type, string name) => Same(type, core.GetTypeByMetadataName("CuiGuang." + name));
        bool Vector(ITypeSymbol? type) => type?.Name is "Vector2" or "Vector3" or "Vector4" or "Quaternion" &&
            Same(type, system.GetTypeByMetadataName("System.Numerics." + type.Name));
        bool Numeric(ITypeSymbol? type) => type?.SpecialType is SpecialType.System_Boolean or SpecialType.System_Int32
            or SpecialType.System_Int64 or SpecialType.System_Single or SpecialType.System_Double || Vector(type);
        static bool Self(IOperation? value) =>
            value is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance };
        bool OwnField(IFieldReferenceOperation field) => Self(field.Instance) && !field.Field.IsStatic &&
            !field.Field.IsVolatile && field.Field.RefKind == RefKind.None && Same(field.Field.ContainingType, owner);
        bool OwnTransform(IOperation? value) => value is IPropertyReferenceOperation { Property.Name: "transform" } t &&
            Self(t.Instance) && Engine(t.Property.ContainingType, "Behaviour");

        string Bind(string source, string member, ITypeSymbol type, bool write = false)
        {
            if (!Numeric(type)) throw new Unsupported();
            if (!columns.TryGetValue((source, member), out var column))
                columns.Add((source, member), column = new("v" + columns.Count, Full(type)));
            if (write) writes = column.Write = true;
            return column.Name;
        }

        string Statement(IOperation statement, bool terminal)
        {
            switch (statement)
            {
                case IBlockOperation block:
                    var text = new StringBuilder("{");
                    for (int i = 0; i < block.Operations.Length; i++)
                        text.AppendLine(Statement(block.Operations[i], terminal && i == block.Operations.Length - 1));
                    return text.Append('}').ToString();
                case IVariableDeclarationGroupOperation group:
                    var declarations = new StringBuilder();
                    foreach (var declaration in group.Declarations)
                    foreach (var variable in declaration.Declarators)
                    {
                        var symbol = variable.Symbol;
                        if (symbol.RefKind != RefKind.None || !Numeric(symbol.Type) || symbol.IsConst) throw new Unsupported();
                        string local = "l" + locals.Count;
                        locals.Add(symbol, local);
                        declarations.Append(Full(symbol.Type)).Append(' ').Append(local);
                        if (variable.Initializer != null) declarations.Append(" = ").Append(Value(variable.Initializer.Value));
                        declarations.AppendLine(";");
                    }
                    return declarations.ToString();
                case IConditionalOperation { Type: null } test:
                    string condition = Value(test.Condition);
                    string yes = Branch(test.WhenTrue, terminal);
                    string no = test.WhenFalse == null ? "" : "else {" + Branch(test.WhenFalse, terminal) + "}";
                    return $"if ({condition}) {{ {yes} }} {no}";
                case IReturnOperation { ReturnedValue: null }: return "return default;";
                case IEmptyOperation: return ";";
                case IExpressionStatementOperation expression: return Statement(expression.Operation, terminal);
                case IInvocationOperation call when terminal:
                    return FinalCall(call);
                case IAssignmentOperation assignment:
                    var (target, value) = (assignment.Target, Value(assignment.Value));
                    string op = assignment.Syntax is AssignmentExpressionSyntax a ? a.OperatorToken.Text : throw new Unsupported();
                    if (assignment is ICompoundAssignmentOperation compound &&
                        (compound.OperatorMethod != null && !Vector(compound.OperatorMethod.ContainingType) ||
                         compound.InConversion.IsUserDefined || compound.OutConversion.IsUserDefined)) throw new Unsupported();
                    if (target is IPropertyReferenceOperation property && terminal && OwnTransform(property.Instance) &&
                        Engine(property.Property.ContainingType, "Transform"))
                    {
                        var setter = property.Property.Name switch
                        {
                            "position" => "Position", "eulerAngles" => "Euler",
                            "localPosition" => "LocalPosition", "localScale" => "Scale", _ => throw new Unsupported()
                        };
                        if (op is "+=" or "-=") value = Value(target) + " " + op[0] + " (" + value + ")";
                        else if (op != "=") throw new Unsupported();
                        return Command(setter, value);
                    }
                    if (assignment is not (ICompoundAssignmentOperation or ISimpleAssignmentOperation)) throw new Unsupported();
                    return $"{Value(target, true)} {op} {value};";
                case IIncrementOrDecrementOperation inc when inc.OperatorMethod == null:
                    return Value(inc.Target, true) + (inc.Kind == OperationKind.Increment ? "++;" : "--;");
                default: throw new Unsupported();
            }
        }

        // An uncommon branch may perform arbitrary work (spawn, send an RPC, call a
        // property setter). No speculative writes have escaped when it opts out. The
        // main thread will execute the complete original method once for just this row.
        string Branch(IOperation branch, bool terminal)
        {
            bool before = writes;
            int callCount = Calls.Count;
            try { return Statement(branch, terminal); }
            catch (Unsupported)
            {
                writes = before;
                Calls.RemoveRange(callCount, Calls.Count - callCount);
                return "return new(global::CuiGuang.Core.BehaviourOp.Replay);";
            }
        }

        string Command(string name, string value)
        {
            writes = true;
            return $"return new(global::CuiGuang.Core.BehaviourOp.{name}, {value});";
        }

        string FinalCall(IInvocationOperation call)
        {
            var method = call.TargetMethod;
            if (OwnTransform(call.Instance) && Engine(method.ContainingType, "Transform") &&
                method.Name is "Translate" or "Rotate" && call.Arguments is [var argument])
                return Command(method.Name, Value(argument.Value));
            if (!Self(call.Instance) || !Same(method.ContainingType, owner) || !method.ReturnsVoid || method.IsGenericMethod ||
                method.MethodKind != MethodKind.Ordinary || method.Parameters.Length != 0 || method.GetAttributes().Length != 0 ||
                method.PartialImplementationPart != null || method.IsPartialDefinition) throw new Unsupported();
            int index = Calls.Count;
            Calls.Add(method.Name);
            return Command("Invoke", "default, " + index);
        }

        string Property(IPropertyReferenceOperation field)
        {
            var property = field.Property;
            var type = property.ContainingType;
            string name = property.Name;
            if (property.IsStatic && Engine(type, "Time")) return Bind("$time", name, property.Type);
            if (property.IsStatic && Vector(type) && name is "Zero" or "One" or "UnitX" or "UnitY" or "UnitZ" or "UnitW" or "Identity")
                return Full(type) + "." + name;
            if (Engine(type, "Transform") && name is "position" or "eulerAngles" or "localPosition" or "localScale")
            {
                if (OwnTransform(field.Instance)) return Bind("$self", name, property.Type);
                if (field.Instance is IFieldReferenceOperation target && OwnField(target))
                    return Bind(target.Field.Name, name, property.Type);
            }
            if (Engine(type, "Core.GameObject") && name is "Position" or "WorldPosition" or "Rotation" or "Scale" &&
                field.Instance is IFieldReferenceOperation obj && OwnField(obj))
                return Bind(obj.Field.Name, name, property.Type);
            throw new Unsupported();
        }

        string Arguments(IEnumerable<IArgumentOperation> arguments)
        {
            var result = new List<string>();
            foreach (var arg in arguments)
            {
                if (arg.Parameter?.Ordinal != result.Count || arg.Parameter.RefKind != RefKind.None ||
                    arg.ArgumentKind != ArgumentKind.Explicit) throw new Unsupported();
                result.Add(Value(arg.Value));
            }
            return string.Join(", ", result);
        }

        string Call(IInvocationOperation call)
        {
            var method = call.TargetMethod;
            if (method.IsGenericMethod || method.IsExtensionMethod || method.MethodKind != MethodKind.Ordinary)
                throw new Unsupported();
            var type = method.ContainingType;
            if (Engine(type, "Input") && method.Name is "GetAxis" or "GetKey" or "GetKeyDown" or "GetKeyUp" &&
                call.Arguments is [var input] && input.Value.ConstantValue is { HasValue: true, Value: string key })
                return Bind("$input:" + method.Name, key, method.ReturnType);
            if (Vector(type) && method.Name is "Length" or "LengthSquared" or "Distance" or "DistanceSquared" or "Normalize"
                or "Lerp" or "Dot" or "Cross" or "Reflect" or "Min" or "Max" or "Clamp" or "Abs" or "Transform" or "Slerp"
                || (Same(type, system.GetTypeByMetadataName("System.MathF")) || Same(type, system.GetTypeByMetadataName("System.Math"))) &&
                method.Name is "Abs" or "Sin" or "Cos" or "Tan" or "Atan2" or "Sqrt" or "Min" or "Max" or "Clamp"
                    or "Pow" or "Floor" or "Ceiling" or "Round" or "Sign" or "Exp" or "Log")
            {
                string receiver = method.IsStatic ? Full(type) : "(" + Value(call.Instance!) + ")";
                return receiver + "." + method.Name + "(" + Arguments(call.Arguments) + ")";
            }
            throw new Unsupported();
        }

        string Value(IOperation expr, bool write = false)
        {
            if (!Numeric(expr.Type)) throw new Unsupported();
            if (write && expr is not (IFieldReferenceOperation or ILocalReferenceOperation)) throw new Unsupported();
            if (expr.ConstantValue is { HasValue: true, Value: { } constant })
                return constant switch
                {
                    bool b => b ? "true" : "false",
                    int i => i.ToString(CultureInfo.InvariantCulture),
                    long n => n.ToString(CultureInfo.InvariantCulture) + "L",
                    float f when float.IsFinite(f) => f.ToString("R", CultureInfo.InvariantCulture) + "f",
                    double d when double.IsFinite(d) => d.ToString("R", CultureInfo.InvariantCulture) + "d",
                    _ => throw new Unsupported()
                };
            switch (expr)
            {
                case ILocalReferenceOperation local when locals.TryGetValue(local.Local, out var id): return id;
                case IFieldReferenceOperation field when OwnField(field):
                    return Bind(field.Field.Name, "", field.Type!, write);
                case IFieldReferenceOperation field when Vector(field.Field.ContainingType) && field.Instance != null &&
                    field.Field.Name is "X" or "Y" or "Z" or "W":
                    return Value(field.Instance, write) + "." + field.Field.Name;
                case IPropertyReferenceOperation property: return Property(property);
                case IInvocationOperation call: return Call(call);
                case IObjectCreationOperation { Initializer: null } creation when Vector(creation.Type):
                    return "new " + Full(creation.Type!) + "(" + Arguments(creation.Arguments) + ")";
                case IConversionOperation { OperatorMethod: null } cast:
                    return "((" + Full(cast.Type!) + ")(" + Value(cast.Operand) + "))";
                case IBinaryOperation binary when binary.Syntax is BinaryExpressionSyntax b &&
                    (binary.OperatorMethod == null || Vector(binary.OperatorMethod.ContainingType)):
                    if (binary.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals &&
                        UnwrapReference(binary.LeftOperand) is IFieldReferenceOperation target && OwnField(target) &&
                        (Engine(target.Type, "Transform") || Engine(target.Type, "Core.GameObject")) &&
                        binary.RightOperand.ConstantValue is { HasValue: true, Value: null })
                        return (binary.OperatorKind == BinaryOperatorKind.Equals ? "!" : "") +
                            Bind(target.Field.Name, "$present", binary.Type!);
                    return "(" + Value(binary.LeftOperand) + " " + b.OperatorToken.Text + " " + Value(binary.RightOperand) + ")";
                case IUnaryOperation unary when unary.Syntax is PrefixUnaryExpressionSyntax u &&
                    (unary.OperatorMethod == null || Vector(unary.OperatorMethod.ContainingType)):
                    return "(" + u.OperatorToken.Text + "(" + Value(unary.Operand) + "))";
                case IConditionalOperation { WhenFalse: { } alternate } test:
                    return "(" + Value(test.Condition) + " ? " + Value(test.WhenTrue) + " : " + Value(alternate) + ")";
                case IDefaultValueOperation: return "default(" + Full(expr.Type!) + ")";
                default: throw new Unsupported();
            }
        }

        static IOperation UnwrapReference(IOperation value) =>
            value is IConversionOperation { Conversion.IsReference: true, IsImplicit: true } cast ? cast.Operand : value;
    }
}
