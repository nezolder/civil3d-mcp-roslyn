using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Civil3DMcpPlugin;

/// <summary>
/// A named query still arrives as the exact literal-bound C# used in the audit.
/// Only extract the simple initializers the server identified. Roslyn supplies
/// the actual literal values, including escapes, suffixes and signed numbers.
/// A different shape keeps the normal exact-text path. The cache holds only
/// the rewritten script. Arguments belong to the current script context.
/// </summary>
internal static class QueryParameters
{
  private static readonly CSharpParseOptions Options = new(LanguageVersion.Latest, kind: SourceCodeKind.Script);

  internal static (string Code, object[] Values)? Prepare(
    string code, IReadOnlyCollection<string>? names, CancellationToken token = default)
  {
    if (names == null || names.Count == 0) return null;
    var pending = names.ToHashSet(StringComparer.Ordinal);
    if (pending.Count != names.Count) return null;
    var tree = CSharpSyntaxTree.ParseText(code, Options, cancellationToken: token);
    var root = tree.GetCompilationUnitRoot(token);
    if (root.ContainsDiagnostics || root.ContainsDirectives ||
      root.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "QueryInput")) return null;
    var changes = new List<TextChange>();
    var values = new List<object>();
    foreach (var field in root.Members.OfType<FieldDeclarationSyntax>())
    {
      var declaration = field.Declaration;
      if (field.Modifiers.Count != 0 || declaration.Variables.Count != 1) continue;
      var variable = declaration.Variables[0];
      if (!pending.Remove(variable.Identifier.ValueText)) continue;
      var expression = variable.Initializer?.Value;
      if (expression == null) return null;
      var span = expression.GetLocation().GetLineSpan().Span;
      if (span.Start.Line != span.End.Line) return null;
      var index = values.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
      string read;
      if (expression is ArrayCreationExpressionSyntax array)
      {
        if (array.Type.RankSpecifiers.Count != 1 || array.Type.RankSpecifiers[0].Sizes.Count != 1 ||
          !array.Type.RankSpecifiers[0].Sizes[0].IsKind(SyntaxKind.OmittedArraySizeExpression) ||
          array.Initializer == null || (!declaration.Type.IsVar && !declaration.Type.IsEquivalentTo(array.Type))) return null;
        var items = array.Initializer.Expressions;
        if (array.Type.ElementType is TupleTypeSyntax tuple)
        {
          var fields = tuple.Elements;
          if (fields.Any(f => !Allowed(f.Type) || f.Identifier.IsMissing || f.Identifier.ValueText.Length == 0))
            return null;

          var rows = new object[items.Count][];
          for (int i = 0; i < items.Count; i++)
          {
            token.ThrowIfCancellationRequested();
            if (items[i] is not TupleExpressionSyntax row || row.Arguments.Count != fields.Count) return null;
            rows[i] = new object[fields.Count];
            for (int j = 0; j < fields.Count; j++)
            {
              var arg = row.Arguments[j];
              var value = Scalar(arg.Expression);
              if (value == null || arg.NameColon != null || !Matches(fields[j].Type, value)) return null;
              rows[i][j] = value;
            }
          }
          values.Add(rows);
          var parts = fields.Select((f, j) => $"{f.Identifier.Text}: ({f.Type})__mcpRow[{j}]");
          read = $"global::System.Array.ConvertAll(QueryInput<object[][]>({index}), __mcpRow => ({string.Join(", ", parts)}))";
        }
        else
        {
          var element = array.Type.ElementType;
          if (!Allowed(element)) return null;
          Array list = element.ToString() switch
          {
            "string" => new string[items.Count], "bool" => new bool[items.Count], "double" => new double[items.Count],
            "long" => new long[items.Count], _ => new int[items.Count],
          };
          for (int i = 0; i < items.Count; i++)
          {
            token.ThrowIfCancellationRequested();
            var value = Scalar(items[i]);
            if (value == null || !Matches(element, value)) return null;
            list.SetValue(value, i);
          }
          values.Add(list);
          read = $"QueryInput<{element}[]>({index})";
        }
      }
      else
      {
        var value = Scalar(expression);
        if (value == null || !declaration.Type.IsVar && !Matches(declaration.Type, value)) return null;
        values.Add(value);
        read = $"QueryInput<{TypeName(value)}>({index})";
      }
      changes.Add(new TextChange(expression.Span, read));
      if (pending.Count == 0) break;
    }
    if (pending.Count != 0) return null;
    return (tree.GetText(token).WithChanges(changes).ToString(), values.ToArray());
  }

  private static bool Allowed(TypeSyntax type) =>
    type is PredefinedTypeSyntax && type.ToString() is "string" or "bool" or "double" or "int" or "long";

  private static bool Matches(TypeSyntax type, object value) => Allowed(type) && type.ToString() == TypeName(value);

  private static string TypeName(object value) => value switch
  {
    string => "string", bool => "bool", int => "int", long => "long", double => "double",
    _ => throw new ArgumentException("Expected a query literal."),
  };

  private static object? Scalar(ExpressionSyntax expression)
  {
    if (expression is LiteralExpressionSyntax literal)
      return literal.Token.Value switch
      {
        bool or string or int or long => literal.Token.Value,
        double number when double.IsFinite(number) => number,
        _ => null,
      };
    if (expression is PrefixUnaryExpressionSyntax unary && unary.IsKind(SyntaxKind.UnaryMinusExpression) &&
        unary.Operand is LiteralExpressionSyntax magnitude)
      return magnitude.Token.Value switch
      {
        int n => -n, uint n when n == 2147483648u => int.MinValue, long n => -n,
        double n when double.IsFinite(n) => -n, _ => null,
      };
    return null;
  }
}
