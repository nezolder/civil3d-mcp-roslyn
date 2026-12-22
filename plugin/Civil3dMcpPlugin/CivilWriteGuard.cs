using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Civil3DMcpPlugin;

/// <summary>How a script was sent, which decides what it may change.</summary>
internal enum ScriptCallKind { Query, Preview, Write }

/// <summary>
/// Refuses, before a script runs, changes that would survive a call that is
/// meant to keep nothing. A query and a preview abandon their transaction,
/// but some changes do not belong to it:
///
/// - Civil 3D can apply a change made through an object that is open for read
///   straight to the drawing, past the rollback. That was reported for the
///   grade points of a profile and for an alignment's description on Civil 3D
///   2027 by michaelwachter20/Civil3d-MCP-Unified (MIT, reviewed at bcc5987),
///   where the idea of this check comes from.
/// - An open/close transaction the script starts itself, a commit of the call's
///   own transaction, or a save keeps what the call would have taken back.
///
/// A query is refused every change of Civil 3D data. A preview and a write are
/// refused only what is certain: a change through an object the script opened
/// ForRead and had not opened for write by then. Where an object comes from is
/// followed through variables, casts, patterns, LINQ and the script's own
/// functions; when it cannot be told, a preview gets a note and runs.
///
/// Like <see cref="ScriptSandbox"/> it reads what the compiler resolved and is
/// a guard rail, not a security boundary.
///
/// Civil 3D 2025 loads its own Roslyn 4.0 and the plugin runs on that one: a
/// syntax type that came later is missing there, and the method that names it
/// fails as a whole. CI builds and tests with both versions.
/// </summary>
internal static class CivilWriteGuard
{
  internal enum Rule { QueryChange, OpenedForRead, OwnTransaction, Commit, Save }

  internal sealed record Finding(Rule Rule, string Name, int Line);

  /// <summary>
  /// What the guard found in one script; <see cref="Refused"/> is the first
  /// refusal. <see cref="Failure"/> says that a part of the check broke, so the
  /// rest is not to be relied on.
  /// </summary>
  internal sealed record Report(Finding? Refused, IReadOnlyList<Finding> UnknownOwners, string? Failure = null);

  /// <summary>Where the object a script changes comes from.</summary>
  private enum Origin { Unknown, Read, Write, Fresh }

  /// <summary>Whether something in the script has happened by the time another part of it runs.</summary>
  private enum Earlier { No, Maybe, Yes }

  /// <summary>
  /// A call that makes objects writable (UpgradeOpen, a second open for write)
  /// or takes that back (DowngradeOpen): what it was called on or opened by,
  /// the variables behind that, and for a downgrade the calls that opened the
  /// objects. A holder is true when all of it is meant, false when the call
  /// picked one of several objects in it.
  /// </summary>
  private sealed record AccessChange(
    SyntaxNode Call, ExpressionSyntax Held, Dictionary<ISymbol, bool> Holders, bool ById, bool Down,
    IReadOnlyList<ExpressionSyntax> OpenedBy);

  /// <summary>
  /// A place where a statement takes effect: itself, or the call of the
  /// function it is in. Certain is false behind a delegate that is stored or
  /// passed on to run later, if at all.
  /// </summary>
  private readonly record struct Place(SyntaxNode Function, SyntaxNode Node, bool Certain);

  private const string CivilNamespace = "Autodesk.Civil";
  private const string DatabaseNamespace = "Autodesk.AutoCAD.DatabaseServices";
  private const string SettingsNamespace = CivilNamespace + ".Settings";
  private const int MaxDepth = 24;
  private const int MaxSteps = 4_000;

  /// <summary>
  /// First words of the Civil 3D 2025 method names that change data. A name
  /// counts only by its whole first word: AddPVI does, AdditionalStations does
  /// not. Taken from the public methods of the Civil 3D 2025 assemblies.
  /// </summary>
  private static readonly HashSet<string> ChangingWords = new(StringComparer.Ordinal)
  {
    "Add", "Adjust", "Apply", "Assign", "Break", "Clear", "Connect", "Copy", "Create", "Declare", "Delete",
    "Detach", "Disable", "Disconnect", "Enable", "Erase", "Extract", "Fix", "Force", "Import", "Insert", "Lock",
    "Lower", "Match", "Merge", "Migrate", "Minimize", "Mirror", "Move", "Paste", "Raise", "Re", "Rebuild",
    "Remove", "Rename", "Renumber", "Replace", "Reset", "Resize", "Reverse", "Set", "Simplify", "Smooth",
    "Split", "Swap", "Switch", "Try", "Unlock", "Update", "Use",
  };

  /// <summary>Changing methods whose first word also starts harmless ones.</summary>
  private static readonly HashSet<string> ChangingNames = new(StringComparer.Ordinal)
  {
    "CloneAndAddRule", "ExportAsAlignment", "ExportAsGradingFeatureLine", "ExportAsPolyline3d",
    "ExportAsPolyline3dCollection", "ExportAsProfile", "ExportFeatureLinesAsCogoPoints", "ExportSolids", "ExportTo",
    "SaveAsBandSetStyle",
  };

  /// <summary>LINQ methods that hand on every item; the others pick.</summary>
  private static readonly HashSet<string> WholeSequence = new(StringComparer.Ordinal)
  {
    "Append", "AsEnumerable", "Cast", "Concat", "Distinct", "GroupBy", "OfType", "OrderBy", "OrderByDescending",
    "Prepend", "Reverse", "Select", "SelectMany", "ThenBy", "ThenByDescending", "ToArray", "ToDictionary",
    "ToHashSet", "ToList", "ToLookup", "Union",
  };

  /// <summary>LINQ methods that read a sequence to its end; First or Any stop early.</summary>
  private static readonly HashSet<string> ReadsAll = new(StringComparer.Ordinal)
  {
    "Aggregate", "Average", "Count", "LongCount", "Max", "Min", "Sum", "ToArray", "ToDictionary", "ToHashSet", "ToList", "ToLookup",
  };

  /// <summary>Methods of a list after which an index can mean another item.</summary>
  private static readonly HashSet<string> Reorders = new(StringComparer.Ordinal)
  {
    "Clear", "Insert", "InsertRange", "Remove", "RemoveAll", "RemoveAt", "RemoveRange", "Reverse", "Sort",
  };

  // One script is often sent again; its compilation is cached with it.
  private static readonly ConditionalWeakTable<Compilation, Report?[]> Reports = new();

  /// <summary>Throws when the script must not run as this kind of call.</summary>
  public static void Validate(Compilation compilation, ScriptCallKind kind)
  {
    if (Inspect(compilation, kind).Refused is not { } found) return;
    throw new JsonRpcDispatchException("CIVIL3D.SANDBOX_VIOLATION", Describe(found, kind) + " Nothing was run.");
  }

  internal static string Describe(Finding found, ScriptCallKind kind)
  {
    var place = $"'{found.Name}' at script line {found.Line}";
    return found.Rule switch
    {
      Rule.QueryChange =>
        $"Script blocked in civil3d_query: {place} changes Civil 3D data, and Civil 3D can keep such a change " +
        "although a query is never committed. Send it with civil3d_execute; preview: true shows it without keeping it.",
      Rule.OpenedForRead =>
        $"Script blocked: {place} changes an object the script opened with OpenMode.ForRead. Civil 3D can apply " +
        "that outside the transaction, where a preview or a failed write cannot take it back. Open the object " +
        "with OpenMode.ForWrite, or call UpgradeOpen() on it first.",
      Rule.OwnTransaction =>
        $"Script blocked in a {(kind == ScriptCallKind.Query ? "query" : "preview")}: {place} opens an object for " +
        "write outside the call's transaction, so the change would stay. Use the script's own Transaction in civil3d_execute.",
      Rule.Save =>
        $"Script blocked in a {(kind == ScriptCallKind.Query ? "query" : "preview")}: {place} writes a drawing file, " +
        "and this call must keep nothing. Send the change with civil3d_execute and saveDrawing: true.",
      _ =>
        $"Script blocked: {place} commits the call's own Transaction. civil3d_execute commits it after the script, " +
        "and a query or a preview must not. Leave the line out; to refuse a write use RejectWrite.",
    };
  }

  /// <summary>
  /// Notes for a preview that changes a part of a Civil object whose owner's
  /// open mode the check could not tell.
  /// </summary>
  internal static IEnumerable<ApiNote> PreviewNotes(Compilation compilation)
    => Inspect(compilation, ScriptCallKind.Preview).UnknownOwners
      .Take(1)
      .Select(found => new ApiNote(
        "preview-open-mode",
        found.Name,
        found.Line,
        "field",
        "The check could not tell that what is changed here is open for write. If its owner was opened ForRead, " +
          "Civil 3D can keep the change although this was a preview. Read the value back before the real call.",
        "writing"));

  /// <summary>A note for any call whose check broke; without it a hole in the guard would look like a pass.</summary>
  internal static IEnumerable<ApiNote> FailureNotes(Compilation compilation, ScriptCallKind kind)
  {
    if (Inspect(compilation, kind).Failure is { } failure)
    {
      yield return new ApiNote(
        "write-guard-incomplete",
        "CivilWriteGuard",
        1,
        "plugin",
        "The check of what this call may change broke off (" + failure + "), so a change that a rollback cannot take " +
          "back may have passed. Report it as a fault of the plugin, and read values back after a query or a preview.",
        "writing");
    }
  }

  internal static Report Inspect(Compilation compilation, ScriptCallKind kind)
  {
    var reports = Reports.GetValue(compilation, _ => new Report?[3]);
    return reports[(int)kind] ??= new Walker(compilation, kind).Run();
  }

  private sealed class Walker
  {
    private readonly Compilation _compilation;
    private readonly ScriptCallKind _kind;
    private readonly List<AccessChange> _accessChanges = new();
    private readonly Dictionary<ISymbol, IReadOnlyList<(ExpressionSyntax Expression, int? Part)>> _values = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<SyntaxNode, IReadOnlyList<Place>> _places = new();
    private int _steps;
    private string? _failure;
    /// <summary>The change being judged; null while a source is followed for another reason.</summary>
    private SyntaxNode? _at;
    private SemanticModel _model = null!;
    private SyntaxNode _root = null!;

    public Walker(Compilation compilation, ScriptCallKind kind)
    {
      _compilation = compilation;
      _kind = kind;
    }

    public Report Run()
    {
      Finding? refused = null;
      var unknown = new List<Finding>();
      foreach (var tree in _compilation.SyntaxTrees)
      {
        _model = _compilation.GetSemanticModel(tree);
        _root = tree.GetRoot();
        CollectWriteAccess();
        foreach (var node in _root.DescendantNodes())
        {
          var found = node switch
          {
            SimpleNameSyntax name => InspectName(name, unknown),
            AssignmentExpressionSyntax assignment => InspectTarget(assignment.Left, unknown),
            PrefixUnaryExpressionSyntax prefix when IsStep(prefix.Kind()) => InspectTarget(prefix.Operand, unknown),
            PostfixUnaryExpressionSyntax postfix when IsStep(postfix.Kind()) => InspectTarget(postfix.Operand, unknown),
            _ => null,
          };
          if (found is null) continue;
          refused = found;
          break;
        }
        if (refused is not null) break;
      }
      return new Report(refused, unknown, _failure);
    }

    private static bool IsStep(SyntaxKind kind) => kind
      is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression
      or SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression;

    /// <summary>Where the script opens objects and ids for write, or gives that up again.</summary>
    private void CollectWriteAccess()
    {
      _accessChanges.Clear();
      _values.Clear();
      _places.Clear();
      foreach (var call in _root.DescendantNodes().OfType<InvocationExpressionSyntax>())
      {
        if (NameOf(call.Expression) is not { } name) continue;
        var down = name.Identifier.ValueText is "DowngradeOpen" or "DowngradeToNotify";
        var byId = !down && !IsUpgrade(name);
        var held = !byId ? ReceiverOf(name) : OpenModeOf(call) == Origin.Write ? IdOf(call) : null;
        if (held is null) continue;
        var holders = new Dictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
        CollectHolders(held, holders, true, 0);
        _accessChanges.Add(new AccessChange(call, held, holders, byId, down, down ? SourcesOf(held) : Array.Empty<ExpressionSyntax>()));
      }
    }

    private static bool IsUpgrade(SimpleNameSyntax name) => name.Identifier.ValueText is "UpgradeOpen" or "UpgradeFromNotify";

    /// <summary>
    /// The variables an expression is made of, and those they were set from;
    /// each with whether the expression means all of it.
    /// </summary>
    private void CollectHolders(ExpressionSyntax expression, Dictionary<ISymbol, bool> into, bool whole, int depth)
    {
      if (depth > MaxDepth) return;
      foreach (var name in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
      {
        var symbol = _model.GetSymbolInfo(name).Symbol;
        if (symbol is null || !IsVariable(symbol)) continue;
        var all = whole && MeansAllOf(name, expression);
        if (into.TryGetValue(symbol, out var known) && (known || !all)) continue;
        into[symbol] = all;
        var values = ValuesOf(symbol);
        var one = IsList(TypeOf(symbol)) || values.Count(value => value.Expression is not (LiteralExpressionSyntax or DefaultExpressionSyntax)) <= 1;
        foreach (var value in values) CollectHolders(value.Expression, into, all && one, depth + 1);
      }
    }

    /// <summary>False when the expression takes one item out of what the name stands for, or one of two alternatives.</summary>
    private bool MeansAllOf(SyntaxNode name, SyntaxNode expression)
    {
      for (var node = name; node != expression && node.Parent is { } parent; node = parent)
      {
        if (parent is ElementAccessExpressionSyntax or ConditionalExpressionSyntax || parent.IsKind(SyntaxKind.CoalesceExpression)) return false;
        if (parent is InvocationExpressionSyntax call && (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method
          || method.ContainingNamespace?.ToDisplayString() != "System.Linq" || !WholeSequence.Contains(method.Name))) return false;
      }
      return true;
    }

    private Finding? InspectName(SimpleNameSyntax name, List<Finding> unknown)
    {
      var text = name.Identifier.ValueText;
      if (text == "Commit") return InspectCommit(name);
      if (text is "GetObject" or "Open") return InspectOwnTransaction(name);
      if (IsUpgrade(name)) return InspectOwnUpgrade(name);
      if (text is "Save" or "SaveAs" or "CloseAndSave") return InspectSave(name);
      if (!IsChangingName(text)) return null;

      var info = _model.GetSymbolInfo(name);
      if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is not IMethodSymbol method
        || method.MethodKind is not (MethodKind.Ordinary or MethodKind.ReducedExtension)
        || !IsCivil(method.ContainingType))
      {
        return null;
      }
      return Judge(method, method.IsStatic ? null : ReceiverOf(name), method.IsStatic, name, unknown);
    }

    private Finding? InspectTarget(ExpressionSyntax target, List<Finding> unknown)
    {
      target = Unwrap(target);
      if (target is TupleExpressionSyntax tuple)
      {
        return tuple.Arguments.Select(item => InspectTarget(item.Expression, unknown)).FirstOrDefault(found => found is not null);
      }
      // A name inside "new X { Name = ... }" sets a new object, not one in the drawing.
      if (target is IdentifierNameSyntax or ImplicitElementAccessSyntax && target.Parent?.Parent is InitializerExpressionSyntax) return null;
      if (_model.GetSymbolInfo(target).Symbol is not (IPropertySymbol or IFieldSymbol) || _model.GetSymbolInfo(target).Symbol is not { } member
        || !IsCivil(member.ContainingType) || member.ContainingType.IsValueType)
      {
        return null;
      }
      var receiver = target switch
      {
        ElementAccessExpressionSyntax element => element.Expression,
        _ when NameOf(target) is { } name => ReceiverOf(name),
        _ => null,
      };
      return Judge(member, receiver, member.IsStatic, target, unknown);
    }

    /// <summary>One change of Civil 3D data: refused, allowed, or allowed with a note.</summary>
    private Finding? Judge(ISymbol member, ExpressionSyntax? receiver, bool isStatic, SyntaxNode at, List<Finding> unknown)
    {
      _at = at;
      try
      {
        return JudgeAt(member, receiver, isStatic, at, unknown);
      }
      finally
      {
        _at = null;
      }
    }

    private Finding? JudgeAt(ISymbol member, ExpressionSyntax? receiver, bool isStatic, SyntaxNode at, List<Finding> unknown)
    {
      if (member.ContainingType.IsValueType) return null;
      var origin = receiver is null ? Origin.Unknown : IsHeldForWrite(receiver) ? Origin.Write : OriginOf(receiver);
      if (origin == Origin.Fresh) return null;

      if (_kind == ScriptCallKind.Query) return Found(Rule.QueryChange, member, at);
      if (origin == Origin.Read) return Found(Rule.OpenedForRead, member, at);
      // A whole object that is not open for write refuses most changes itself,
      // and a collection of the document (CivilDoc.CogoPoints) was not opened
      // by the script; a part of an object is worth a note.
      if (origin == Origin.Unknown && !isStatic && !IsDatabaseObject(member.ContainingType)
        && (InNamespace(member.ContainingType, SettingsNamespace) || !SourcesOf(receiver!).All(IsDocument)))
      {
        unknown.Add(Found(Rule.OpenedForRead, member, at));
      }
      return null;
    }

    private Finding? InspectCommit(SimpleNameSyntax name)
    {
      if (_model.GetSymbolInfo(name).Symbol is not IMethodSymbol method || ReceiverOf(name) is not { } receiver) return null;
      return IsCallTransaction(receiver) ? Found(Rule.Commit, method, name) : null;
    }

    /// <summary>In a call that keeps nothing: a drawing file written by the script.</summary>
    private Finding? InspectSave(SimpleNameSyntax name)
    {
      if (_kind == ScriptCallKind.Write) return null;
      var info = _model.GetSymbolInfo(name);
      return (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol method
        && (IsType(method.ContainingType, DatabaseNamespace, "Database")
          || IsType(method.ContainingType, "Autodesk.AutoCAD.ApplicationServices", "DocumentExtension"))
          ? Found(Rule.Save, method, name)
          : null;
    }

    /// <summary>Whether an expression is the transaction the call handed to the script.</summary>
    private bool IsCallTransaction(ExpressionSyntax expression)
      => SourcesOf(expression).Any(source => _model.GetSymbolInfo(source).Symbol
        is (IPropertySymbol or IFieldSymbol or IParameterSymbol) and { } symbol
        && (symbol.Name == "Transaction" && !IsVariable(symbol)
          || symbol.Name == "TopTransaction" && symbol.ContainingNamespace?.ToDisplayString() == DatabaseNamespace));

    /// <summary>In a call that keeps nothing: an object opened for write in a transaction of its own.</summary>
    private Finding? InspectOwnTransaction(SimpleNameSyntax name)
    {
      if (_kind == ScriptCallKind.Write) return null;
      var call = name.FirstAncestorOrSelf<InvocationExpressionSyntax>();
      return call is not null && NameOf(call.Expression) == name && OpenModeOf(call) != Origin.Read && OpensOutside(call)
        && _model.GetSymbolInfo(call).Symbol is { } method
          ? Found(Rule.OwnTransaction, method, name)
          : null;
    }

    /// <summary>The same in two steps: opened there for read, then upgraded.</summary>
    private Finding? InspectOwnUpgrade(SimpleNameSyntax name)
    {
      if (_kind == ScriptCallKind.Write || ReceiverOf(name) is not { } receiver) return null;
      return SourcesOf(receiver).OfType<InvocationExpressionSyntax>().Any(OpensOutside)
        && _model.GetSymbolInfo(name).Symbol is { } method
          ? Found(Rule.OwnTransaction, method, name)
          : null;
    }

    /// <summary>Whether a call opens an object outside the call's transaction: in an open/close transaction, or by its id alone.</summary>
    private bool OpensOutside(InvocationExpressionSyntax call)
    {
      if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || !TakesOpenMode(method)
        || NameOf(call.Expression) is not { } name) return false;
      return name.Identifier.ValueText == "Open"
        ? IsType(method.ContainingType, DatabaseNamespace, "ObjectId")
        : name.Identifier.ValueText == "GetObject" && ReceiverOf(name) is { } receiver && IsOpenCloseTransaction(receiver);
    }

    private bool IsOpenCloseTransaction(ExpressionSyntax expression)
      // "Transaction tr = manager.StartOpenCloseTransaction()" hides the type, its source does not.
      => SourcesOf(expression).Append(Unwrap(expression)).Any(source =>
        IsType(_model.GetTypeInfo(source).Type as INamedTypeSymbol, DatabaseNamespace, "OpenCloseTransaction"));

    // Where an object comes from.

    private Origin OriginOf(ExpressionSyntax expression)
    {
      var origins = SourcesOf(expression).Select(Classify).Where(origin => origin is not null).Distinct().ToList();
      return origins.Count switch
      {
        1 => origins[0]!.Value,
        2 when origins.Contains(Origin.Write) && origins.Contains(Origin.Fresh) => Origin.Write,
        _ => Origin.Unknown,
      };
    }

    /// <summary>What one source says; null for one that holds no object, such as "null".</summary>
    private Origin? Classify(ExpressionSyntax source)
    {
      switch (source)
      {
        case LiteralExpressionSyntax or DefaultExpressionSyntax or ThrowExpressionSyntax:
          return null;
        case BaseObjectCreationExpressionSyntax creation:
          return IsCivil(_model.GetTypeInfo(creation).Type as INamedTypeSymbol) ? Origin.Fresh : Origin.Unknown;
        case InvocationExpressionSyntax call when OpenModeOf(call) is { } mode:
          if (mode == Origin.Write) return IsDowngraded(call) ? Origin.Unknown : mode;
          if (mode != Origin.Read || IdOf(call) is not { } id) return mode;
          if (WriteAccess(change => change.ById && IsSame(change.Held, id) ? true : null, null) == Earlier.Yes) return Origin.Write;
          return MayBeOpenedForWrite(id) ? Origin.Unknown : mode;
      }
      return _model.GetSymbolInfo(source).Symbol is { } symbol && WriteAccess(symbol) == Earlier.Yes ? Origin.Write : Origin.Unknown;
    }

    // Whether an object is open for write by the time it is changed.

    private Earlier WriteAccess(ISymbol holder)
      => WriteAccess(change => !change.ById && change.Holders.TryGetValue(holder, out var all) ? all : null, holder);

    /// <summary>
    /// Whether one of the matching calls has made the object writable when the
    /// judged change runs. A match is true for the object itself and false for
    /// one of several it may be. A downgrade or another value for the variable
    /// in between leaves it open.
    /// </summary>
    private Earlier WriteAccess(Func<AccessChange, bool?> match, ISymbol? holder)
    {
      if (_at is null) return Earlier.No;
      var result = Earlier.No;
      foreach (var up in _accessChanges)
      {
        if (up.Down || match(up) is not { } certain) continue;
        var earlier = HappensBefore(up.Call, _at, holder);
        if (earlier == Earlier.Yes && (!certain || IsUndone(up, holder is null ? VariablesOf(up.Held) : new[] { holder }))) earlier = Earlier.Maybe;
        if (earlier > result) result = earlier;
      }
      return result;
    }

    /// <summary>Whether the object is downgraded, or a variable it was found by means another one, before the judged change.</summary>
    private bool IsUndone(AccessChange up, IReadOnlyCollection<ISymbol> variables)
    {
      bool Between(SyntaxNode node)
        => HappensBefore(up.Call, node, null) == Earlier.Yes && HappensBefore(node, _at!, null) != Earlier.No;
      return _accessChanges.Any(down => down.Down && down.Holders.Keys.Any(up.Holders.ContainsKey) && Between(down.Call))
        || _root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => variables.Any(variable => variable.Name == name.Identifier.ValueText)
          && IsSetAt(name) && _model.GetSymbolInfo(name).Symbol is { } symbol && variables.Contains(symbol, SymbolEqualityComparer.Default)
          && Between(name));
    }

    private IReadOnlyCollection<ISymbol> VariablesOf(ExpressionSyntax expression)
      => expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Select(name => _model.GetSymbolInfo(name).Symbol)
        .OfType<ISymbol>().Where(IsVariable).ToList();

    /// <summary>Whether a variable, or an item of the list in it, gets another value here.</summary>
    private static bool IsSetAt(IdentifierNameSyntax name)
    {
      ExpressionSyntax target = name;
      while (target.Parent is ElementAccessExpressionSyntax element && element.Expression == target) target = element;
      return target.Parent switch
      {
        AssignmentExpressionSyntax set => set.Left == target,
        PrefixUnaryExpressionSyntax step => IsStep(step.Kind()),
        PostfixUnaryExpressionSyntax step => IsStep(step.Kind()),
        ArgumentSyntax passed => !passed.RefKindKeyword.IsKind(SyntaxKind.None) && !passed.RefKindKeyword.IsKind(SyntaxKind.InKeyword),
        MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } member => member.Expression == target
          && Reorders.Contains(member.Name.Identifier.ValueText),
        _ => false,
      };
    }

    /// <summary>Whether the change is made on the very expression that was upgraded: rows[i].line.UpgradeOpen(), then rows[i].line.</summary>
    private bool IsHeldForWrite(ExpressionSyntax receiver)
      => receiver.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(part => part is not IdentifierNameSyntax
        // Another call can hand out another object: queue.Dequeue(), then queue.Dequeue().
        && part.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().All(call => OpenModeOf(call) is not null)
        && WriteAccess(change => !change.ById && IsSame(change.Held, part) ? true : null, null) == Earlier.Yes);

    /// <summary>The same text about the same variables.</summary>
    private bool IsSame(ExpressionSyntax one, ExpressionSyntax other)
      => SyntaxFactory.AreEquivalent(one, other)
        && one.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Zip(other.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
          .All(pair => SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(pair.First).Symbol, _model.GetSymbolInfo(pair.Second).Symbol));

    /// <summary>
    /// Whether another call may have made the object of this id writable: one
    /// that got it by an id from the same variable or list. The closest shared
    /// variable decides: in a loop over a list each round has an id of its own.
    /// </summary>
    private bool MayBeOpenedForWrite(ExpressionSyntax id)
    {
      if (_at is null) return false;
      var ids = new List<ISymbol>();
      CollectIds(id, ids, 0);
      return _accessChanges.Any(up => !up.Down
        && !(ItemOf(up.Held) is { } one && ItemOf(id) is { } other && one != other)
        && ids.FirstOrDefault(up.Holders.ContainsKey) is { } shared
        && HappensBefore(up.Call, _at, shared) != Earlier.No);
    }

    /// <summary>The number in ids[0], when it is written out.</summary>
    private static string? ItemOf(ExpressionSyntax expression)
      => Unwrap(expression) is ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: LiteralExpressionSyntax number }] }
        ? number.Token.ValueText
        : null;

    /// <summary>The variables that hold the id or the list it is from; the object that handed the list out is not one.</summary>
    private void CollectIds(ExpressionSyntax expression, List<ISymbol> into, int depth)
    {
      if (depth > MaxDepth) return;
      foreach (var name in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
      {
        if (_model.GetSymbolInfo(name).Symbol is not { } symbol || !IsVariable(symbol) || !HoldsIds(TypeOf(symbol))
          || into.Contains(symbol, SymbolEqualityComparer.Default)) continue;
        into.Add(symbol);
        foreach (var value in ValuesOf(symbol)) CollectIds(value.Expression, into, depth + 1);
      }
    }

    private static bool HoldsIds(ITypeSymbol? type) => type switch
    {
      IArrayTypeSymbol array => HoldsIds(array.ElementType),
      INamedTypeSymbol named => IsType(named, DatabaseNamespace, "ObjectId") || IsType(named, DatabaseNamespace, "ObjectIdCollection")
        || named.TypeArguments.Any(HoldsIds),
      _ => false,
    };

    /// <summary>Whether an object this call opened for write may be downgraded before the judged change; a later upgrade is found with its variable.</summary>
    private bool IsDowngraded(InvocationExpressionSyntax opened)
      => _at is not null && _accessChanges.Any(change => change.Down && change.OpenedBy.Contains(opened)
        && HappensBefore(change.Call, _at, _model.GetSymbolInfo(Unwrap(change.Held)).Symbol) != Earlier.No);

    /// <summary>
    /// Compares two places in the innermost function where both take effect,
    /// by their order in the text. A call in a function nobody calls never does.
    /// </summary>
    private Earlier HappensBefore(SyntaxNode first, SyntaxNode second, ISymbol? holder)
    {
      var firsts = PlacesOf(first);
      foreach (var level in PlacesOf(second).GroupBy(place => place.Function))
      {
        var pairs = firsts.Where(place => place.Function == level.Key)
          .SelectMany(place => level.Where(other => other.Node != place.Node), (place, other) => (place, other))
          .ToList();
        if (pairs.Count == 0) continue;
        return pairs.Max(pair => InOrder(pair.place.Node, pair.other.Node, level.Key, holder) is var order
          && order == Earlier.Yes && !pair.place.Certain ? Earlier.Maybe : order);
      }
      return Earlier.No;
    }

    private Earlier InOrder(SyntaxNode first, SyntaxNode second, SyntaxNode function, ISymbol? holder)
    {
      // An argument is evaluated before the call it is passed to.
      if (second.Span.Contains(first.Span)) return Earlier.Yes;
      var common = first.AncestorsAndSelf().First(node => node.Span.Contains(second.Span));
      var exclusive = common switch
      {
        IfStatementSyntax { Else: { } other } choice => choice.Statement.Span.Contains(first.Span) && other.Span.Contains(second.Span)
          || choice.Statement.Span.Contains(second.Span) && other.Span.Contains(first.Span),
        ConditionalExpressionSyntax choice => !choice.Condition.Span.Contains(first.Span) && !choice.Condition.Span.Contains(second.Span),
        SwitchStatementSyntax choice => !choice.Expression.Span.Contains(first.Span) && !choice.Expression.Span.Contains(second.Span),
        _ => false,
      };
      if (!exclusive && first.SpanStart < second.SpanStart) return IsSkippable(first, common, holder) ? Earlier.Maybe : Earlier.Yes;

      // In the next round of a loop, unless each round has a variable of its own.
      for (var node = common; node is not null && node != function; node = node.Parent)
      {
        if (IsLoop(node) && holder?.DeclaringSyntaxReferences.Any(declared => node.Span.Contains(declared.Span)) != true)
        {
          return Earlier.Maybe;
        }
      }
      return Earlier.No;
    }

    /// <summary>
    /// Whether the text up to the common part may run without this statement:
    /// it is in a branch, in a loop that may have no round, or in a try whose
    /// failure is caught. A foreach over the objects themselves reaches each of
    /// them, unless a round is cut short. The object is writable all the same
    /// after "if (!x.IsWriteEnabled) x.UpgradeOpen()", and when the other branch
    /// opens it for write as well.
    /// </summary>
    private bool IsSkippable(SyntaxNode statement, SyntaxNode common, ISymbol? holder)
    {
      for (var node = statement; node != common && node.Parent is { } parent; node = parent)
      {
        if (parent == common) return false;
        var branch = parent switch
        {
          IfStatementSyntax choice => node == choice.Statement && !OpensForWrite(choice.Else, holder)
            && !MeansWritable(choice.Condition, false, statement, holder),
          ElseClauseSyntax { Parent: IfStatementSyntax choice } => !OpensForWrite(choice.Statement, holder)
            && !MeansWritable(choice.Condition, true, statement, holder),
          SwitchSectionSyntax or SwitchExpressionArmSyntax or CatchClauseSyntax => true,
          CommonForEachStatementSyntax loop when node == loop.Statement && IsCutShort(loop, statement) => true,
          DoStatementSyntax loop => node == loop.Statement && IsCutShort(loop, statement),
          ForEachStatementSyntax loop => node == loop.Statement && !statement.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Any(name => name.Identifier.ValueText == loop.Identifier.ValueText),
          ForEachVariableStatementSyntax loop => node == loop.Statement && !statement.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Any(name => loop.Variable.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Any(own => own.Identifier.ValueText == name.Identifier.ValueText)),
          ForStatementSyntax loop => node == loop.Statement || node is ExpressionSyntax step && loop.Incrementors.Contains(step),
          WhileStatementSyntax loop => node == loop.Statement,
          ConditionalExpressionSyntax choice => node != choice.Condition,
          BinaryExpressionSyntax both => node == both.Right
            && both.Kind() is SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression,
          TryStatementSyntax attempt => node == attempt.Block && attempt.Catches.Count > 0,
          _ => false,
        };
        if (branch) return true;
      }
      return false;
    }

    /// <summary>
    /// Whether the object the statement upgrades is surely open for write when
    /// the condition has this value: x.IsWriteEnabled itself, not one of another
    /// object. A null has nothing to change.
    /// </summary>
    private bool MeansWritable(ExpressionSyntax condition, bool value, SyntaxNode statement, ISymbol? holder)
    {
      bool Means(ExpressionSyntax part, bool when) => MeansWritable(part, when, statement, holder);
      bool IsTheObject(ExpressionSyntax part)
        => holder is not null && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(Unwrap(part)).Symbol, holder)
          || _accessChanges.Any(up => up.Call == statement && !up.ById && IsSame(Unwrap(up.Held), Unwrap(part)));
      return Unwrap(condition) switch
      {
        PrefixUnaryExpressionSyntax not when not.IsKind(SyntaxKind.LogicalNotExpression) => Means(not.Operand, !value),
        BinaryExpressionSyntax both when both.IsKind(SyntaxKind.LogicalAndExpression)
          => value ? Means(both.Left, true) || Means(both.Right, true) : Means(both.Left, false) && Means(both.Right, false),
        BinaryExpressionSyntax either when either.IsKind(SyntaxKind.LogicalOrExpression)
          => value ? Means(either.Left, true) && Means(either.Right, true) : Means(either.Left, false) || Means(either.Right, false),
        BinaryExpressionSyntax compared when compared.Right.IsKind(SyntaxKind.FalseLiteralExpression) && compared.IsKind(SyntaxKind.EqualsExpression)
          => Means(compared.Left, !value),
        BinaryExpressionSyntax compared when compared.Right.IsKind(SyntaxKind.NullLiteralExpression)
          => compared.IsKind(value ? SyntaxKind.EqualsExpression : SyntaxKind.NotEqualsExpression) && IsTheObject(compared.Left),
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsWriteEnabled" } read => value && IsTheObject(read.Expression),
        _ => false,
      };
    }

    /// <summary>
    /// Whether the statement may be passed over in a round of the loop, or in
    /// the function when that is given: a continue or return before it, or a
    /// jump out of the loop anywhere, after which the later rounds never run.
    /// </summary>
    private static bool IsCutShort(SyntaxNode outer, SyntaxNode statement)
      => outer.DescendantNodes(inner => inner == outer || inner is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
        .Any(jump => jump switch
        {
          BreakStatementSyntax => LeftBy(jump, true) == outer,
          ContinueStatementSyntax => jump.SpanStart < statement.SpanStart && LeftBy(jump, false) == outer,
          ReturnStatementSyntax => IsFunction(outer) && (jump.SpanStart < statement.SpanStart
            || statement.Ancestors().TakeWhile(node => node != outer).Any(node => IsLoop(node) && node.Span.Contains(jump.Span))),
          _ => false,
        });

    private static SyntaxNode? LeftBy(SyntaxNode jump, bool orSwitch)
      => jump.Ancestors().FirstOrDefault(node => IsLoop(node) || orSwitch && node is SwitchStatementSyntax);

    private static bool IsLoop(SyntaxNode node)
      => node is ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax;

    private static bool IsFunction(SyntaxNode node)
      => node is LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AnonymousFunctionExpressionSyntax;

    /// <summary>Whether a branch surely upgrades what the variable holds, or sets it to an object opened for write.</summary>
    private bool OpensForWrite(SyntaxNode? branch, ISymbol? holder)
      => branch is not null && holder is not null
        && (_accessChanges.Any(up => !up.Down && !up.ById && branch.Span.Contains(up.Call.Span) && up.Holders.GetValueOrDefault(holder)
            && !IsSkippable(up.Call, branch, holder))
          || branch.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(set =>
            SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(set.Left).Symbol, holder)
            && Unwrap(set.Right) is InvocationExpressionSyntax opened && OpenModeOf(opened) == Origin.Write
            && !IsSkippable(set, branch, holder)));

    /// <summary>
    /// The places where a statement takes effect, innermost first: where it
    /// stands, then every call of the function it is in, and so on outwards. A
    /// lambda takes effect where it is passed on. A statement its function may
    /// pass over is not certain further out.
    /// </summary>
    private IReadOnlyList<Place> PlacesOf(SyntaxNode node)
    {
      if (_places.TryGetValue(node, out var known)) return known;
      var places = new List<Place>();
      var pending = new Queue<(SyntaxNode Node, bool Certain)>();
      var seen = new HashSet<SyntaxNode>();
      pending.Enqueue((node, true));
      while (pending.TryDequeue(out var next))
      {
        if (!seen.Add(next.Node) || seen.Count > MaxSteps) continue;
        var function = next.Node.Ancestors().FirstOrDefault(IsFunction) ?? _root;
        places.Add(new Place(function, next.Node, next.Certain));
        var certain = next.Certain && function != _root && !IsSkippable(next.Node, function, null) && !IsCutShort(function, next.Node);
        if (function is AnonymousFunctionExpressionSyntax lambda)
        {
          // For no item it never runs: only what is done to the items themselves is certain.
          pending.Enqueue((lambda, certain && RunsAtOnce(lambda) && UsesItemOf(lambda, next.Node)));
        }
        else if (function != _root && _model.GetDeclaredSymbol(function) is IMethodSymbol owner)
        {
          foreach (var call in _root.DescendantNodes().OfType<InvocationExpressionSyntax>())
          {
            if (_model.GetSymbolInfo(call).Symbol is IMethodSymbol called
              && SymbolEqualityComparer.Default.Equals(called.OriginalDefinition, owner)) pending.Enqueue((call, certain));
          }
        }
      }
      return _places[node] = places;
    }

    private static bool UsesItemOf(AnonymousFunctionExpressionSyntax lambda, SyntaxNode node)
    {
      var items = lambda switch
      {
        SimpleLambdaExpressionSyntax simple => new[] { simple.Parameter.Identifier.ValueText },
        ParenthesizedLambdaExpressionSyntax full => full.ParameterList.Parameters.Select(item => item.Identifier.ValueText).ToArray(),
        AnonymousMethodExpressionSyntax { ParameterList: { } list } => list.Parameters.Select(item => item.Identifier.ValueText).ToArray(),
        _ => Array.Empty<string>(),
      };
      return node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => items.Contains(name.Identifier.ValueText));
    }

    /// <summary>
    /// Whether a lambda has run when the statement it stands in is done: passed
    /// to a list's own ForEach, or to LINQ that is read to its end there. A LINQ
    /// sequence that is only built has run nothing yet, and First stops early.
    /// </summary>
    private bool RunsAtOnce(AnonymousFunctionExpressionSyntax lambda)
    {
      if (lambda.Parent is not ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }) return false;
      if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method) return false;
      if (method.Name == "ForEach" && (IsList(method.ContainingType) || IsType(method.ContainingType, "System", "Array"))) return true;
      while (method.ContainingNamespace?.ToDisplayString() == "System.Linq")
      {
        if (ReadsAll.Contains(method.Name)) return true;
        if (!WholeSequence.Contains(method.Name) && method.Name != "Where") return false;
        if (call.Parent is CommonForEachStatementSyntax loop && loop.Expression == call) return true;
        if (call.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax next }
          || _model.GetSymbolInfo(next).Symbol is not IMethodSymbol following) return false;
        call = next;
        method = following;
      }
      return false;
    }

    /// <summary>
    /// The expressions an object can come from: the calls that opened it, the
    /// place it was created, or whatever cannot be followed further.
    /// </summary>
    private IReadOnlyList<ExpressionSyntax> SourcesOf(ExpressionSyntax expression)
    {
      var sources = new List<ExpressionSyntax>();
      _steps = 0;
      try
      {
        Follow(expression, sources, new HashSet<ISymbol>(SymbolEqualityComparer.Default), 0);
      }
      catch (Exception error)
      {
        // Not being able to tell must neither fail the script nor clear it, nor stay unseen.
        _failure ??= $"{error.GetType().Name}: {error.Message}";
        sources.Add(expression);
      }
      return sources;
    }

    private void Follow(ExpressionSyntax expression, List<ExpressionSyntax> sources, HashSet<ISymbol> path, int depth)
    {
      expression = Unwrap(expression);
      if (depth > MaxDepth || ++_steps > MaxSteps)
      {
        sources.Add(expression);
        return;
      }

      void Next(ExpressionSyntax? next)
      {
        if (next is null) sources.Add(expression);
        else Follow(next, sources, path, depth + 1);
      }

      switch (expression)
      {
        case ConditionalExpressionSyntax choice:
          Next(choice.WhenTrue);
          Next(choice.WhenFalse);
          return;
        case BinaryExpressionSyntax either when either.IsKind(SyntaxKind.CoalesceExpression):
          Next(either.Left);
          Next(either.Right);
          return;
        case AssignmentExpressionSyntax assignment:
          Next(assignment.Right);
          return;
        case ConditionalAccessExpressionSyntax conditional:
          Next(LastOf(conditional));
          return;
        case ElementAccessExpressionSyntax element:
          Next(element.Expression);
          return;
        case ElementBindingExpressionSyntax binding:
          Next(ConditionalReceiverOf(binding));
          return;
        case ArrayCreationExpressionSyntax { Initializer: { } items }:
          foreach (var item in items.Expressions) Next(item);
          return;
        case ImplicitArrayCreationExpressionSyntax array:
          foreach (var item in array.Initializer.Expressions) Next(item);
          return;
        // [a, ..b] is newer than the Roslyn of Civil 3D 2025, so its types are not named here.
        case { } when expression.GetType().Name == "CollectionExpressionSyntax":
          foreach (var item in expression.ChildNodes()) Next(item.ChildNodes().OfType<ExpressionSyntax>().FirstOrDefault());
          return;
        case BaseObjectCreationExpressionSyntax creation when IsList(_model.GetTypeInfo(creation).Type):
          // An empty list holds nothing yet; what is added to it is found with its variable.
          foreach (var item in creation.Initializer?.Expressions ?? default) Next(item);
          foreach (var argument in creation.ArgumentList?.Arguments ?? default)
          {
            if (IsList(_model.GetTypeInfo(argument.Expression).Type)) Next(argument.Expression);
          }
          return;
        case InvocationExpressionSyntax call:
          FollowCall(call, Next, path);
          return;
      }

      var symbol = _model.GetSymbolInfo(expression).Symbol;
      if (symbol is not null && IsVariable(symbol))
      {
        if (WriteAccess(symbol) != Earlier.No)
        {
          sources.Add(expression);
          return;
        }
        if (!path.Add(symbol)) return;
        var values = ValuesOf(symbol);
        if (values.Count == 0) sources.Add(expression);
        foreach (var value in values)
        {
          if (value.Part is not { } part) Next(value.Expression);
          else FollowPart(value.Expression, null, part, Next, path, depth);
        }
        path.Remove(symbol);
        return;
      }

      var receiver = NameOf(expression) is { } name ? ReceiverOf(name) : null;
      if (receiver is not null && symbol is not null && symbol.ContainingType is { } owner && (owner.IsTupleType || owner.IsAnonymousType))
      {
        FollowPart(receiver, symbol, -1, Next, path, depth);
        return;
      }

      // A part of a Civil object (its PVIs, entities, regions) goes with that
      // object; another whole object it merely points to does not.
      Next(receiver is not null && symbol is IPropertySymbol property && IsCivil(property.ContainingType) && !IsDatabaseObject(property.Type)
        ? receiver
        : null);
    }

    private void FollowCall(InvocationExpressionSyntax call, Action<ExpressionSyntax?> next, HashSet<ISymbol> path)
    {
      if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || OpenModeOf(call) is not null)
      {
        next(null);
        return;
      }

      var receiver = NameOf(call.Expression) is { } name ? ReceiverOf(name) : null;
      if (method.ContainingNamespace?.ToDisplayString() == "System.Linq")
      {
        var arguments = call.ArgumentList.Arguments;
        if (method.Name.StartsWith("Select", StringComparison.Ordinal))
        {
          var lambda = arguments.Select(argument => argument.Expression).OfType<LambdaExpressionSyntax>().FirstOrDefault();
          if (lambda is null) next(null);
          else foreach (var result in ResultsOf(lambda.Body)) next(result);
          return;
        }
        next(method.MethodKind == MethodKind.ReducedExtension ? receiver : arguments.FirstOrDefault()?.Expression);
        return;
      }

      // The script's own function: what it returns.
      if (method.DeclaringSyntaxReferences.FirstOrDefault(reference => reference.SyntaxTree == _root.SyntaxTree)?.GetSyntax() is { } declaration)
      {
        SyntaxNode? body = declaration switch
        {
          LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody?.Expression,
          MethodDeclarationSyntax own => (SyntaxNode?)own.Body ?? own.ExpressionBody?.Expression,
          _ => null,
        };
        if (body is null)
        {
          next(null);
          return;
        }
        if (!path.Add(method.OriginalDefinition)) return;
        foreach (var result in ResultsOf(body)) next(result);
        path.Remove(method.OriginalDefinition);
        return;
      }

      next(!method.IsStatic && (IsCivil(method.ContainingType) || IsList(method.ContainingType)) && !IsWholeObjectOf(method)
        ? receiver
        : null);
    }

    /// <summary>A Civil member that hands out another whole object; a list's own items are what was put in.</summary>
    private static bool IsWholeObjectOf(IMethodSymbol method) => IsCivil(method.ContainingType) && IsDatabaseObject(method.ReturnType);

    /// <summary>One named or numbered part of the tuples or anonymous objects an expression holds.</summary>
    private void FollowPart(
      ExpressionSyntax container, ISymbol? member, int index, Action<ExpressionSyntax?> next, HashSet<ISymbol> path, int depth)
    {
      var holders = new List<ExpressionSyntax>();
      Follow(container, holders, path, depth + 1);
      if (member is IFieldSymbol { CorrespondingTupleField: { } element }
        && element.Name.StartsWith("Item", StringComparison.Ordinal)
        && int.TryParse(element.Name.AsSpan(4), out var number))
      {
        index = number - 1;
      }
      foreach (var holder in holders)
      {
        next(holder switch
        {
          TupleExpressionSyntax tuple when index >= 0 && index < tuple.Arguments.Count => tuple.Arguments[index].Expression,
          AnonymousObjectCreationExpressionSyntax anonymous when member is not null => anonymous.Initializers
            .FirstOrDefault(part => (part.NameEquals?.Name.Identifier.ValueText ?? NameOf(part.Expression)?.Identifier.ValueText) == member.Name)
            ?.Expression,
          _ => null,
        });
      }
    }

    /// <summary>
    /// Everything a variable gets its value from, with the part of it when the
    /// variable takes one item of a tuple. Items put into a list count too. A
    /// variable set in a way that is not understood has none.
    /// </summary>
    private IReadOnlyList<(ExpressionSyntax Expression, int? Part)> ValuesOf(ISymbol symbol)
    {
      if (_values.TryGetValue(symbol, out var known)) return known;
      var values = new List<(ExpressionSyntax, int?)>();
      foreach (var declaration in symbol.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax()))
      {
        switch (declaration)
        {
          case VariableDeclaratorSyntax { Initializer.Value: { } value }:
            values.Add((value, null));
            break;
          case ForEachStatementSyntax loop:
            values.Add((loop.Expression, null));
            break;
          case SingleVariableDesignationSyntax designation when DesignatedBy(designation) is { } matched:
            values.Add(matched);
            break;
          case ParameterSyntax parameter:
            values.AddRange(ArgumentsFor(parameter).Select(argument => (argument, (int?)null)));
            break;
        }
      }

      foreach (var use in _root.DescendantNodes().OfType<IdentifierNameSyntax>())
      {
        if (use.Identifier.ValueText != symbol.Name) continue;
        var added = use.Parent switch
        {
          AssignmentExpressionSyntax assignment when assignment.Left == use => assignment.Right,
          ElementAccessExpressionSyntax { Parent: AssignmentExpressionSyntax set } item when item.Expression == use && set.Left == item => set.Right,
          MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access when access.Expression == use
            && access.Name.Identifier.ValueText is "Add" or "Insert" or "Push" or "Enqueue" or "AddRange"
            => call.ArgumentList.Arguments.LastOrDefault()?.Expression,
          _ => null,
        };
        if (added is null || !SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(use).Symbol, symbol)) continue;
        if (use.Parent is not AssignmentExpressionSyntax && !IsList(TypeOf(symbol))) continue;
        values.Add((added, null));
      }
      return _values[symbol] = values;
    }

    private static ITypeSymbol? TypeOf(ISymbol symbol) => symbol switch
    {
      ILocalSymbol local => local.Type,
      IFieldSymbol field => field.Type,
      IParameterSymbol parameter => parameter.Type,
      _ => null,
    };

    /// <summary>What a name in a pattern ("is Type name", "case Type name") or a deconstruction ("var (a, b) = ...") stands for.</summary>
    private static (ExpressionSyntax Expression, int? Part)? DesignatedBy(SingleVariableDesignationSyntax designation)
    {
      if (designation.Parent is ParenthesizedVariableDesignationSyntax { Parent: DeclarationExpressionSyntax whole } parts)
      {
        var part = parts.Variables.IndexOf(designation);
        return whole.Parent switch
        {
          AssignmentExpressionSyntax assignment when assignment.Left == whole => (assignment.Right, part),
          ForEachVariableStatementSyntax loop => (loop.Expression, part),
          _ => null,
        };
      }

      var node = designation.Parent;
      if (node is not (DeclarationPatternSyntax or RecursivePatternSyntax or VarPatternSyntax)) return null;
      while (node.Parent is UnaryPatternSyntax or ParenthesizedPatternSyntax or BinaryPatternSyntax) node = node.Parent;
      var tested = node.Parent switch
      {
        IsPatternExpressionSyntax test => test.Expression,
        CasePatternSwitchLabelSyntax label => label.FirstAncestorOrSelf<SwitchStatementSyntax>()?.Expression,
        SwitchExpressionArmSyntax arm => (arm.Parent as SwitchExpressionSyntax)?.GoverningExpression,
        _ => null,
      };
      return tested is null ? null : (tested, null);
    }

    private IEnumerable<ExpressionSyntax> ArgumentsFor(ParameterSyntax parameter)
    {
      // items.Where(item => ...), items.ForEach(item => ...): one item of the receiver.
      if (parameter.FirstAncestorOrSelf<LambdaExpressionSyntax>() is { } lambda)
      {
        if (lambda.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
          && NameOf(call.Expression) is { } name && ReceiverOf(name) is { } receiver)
        {
          yield return receiver;
        }
        yield break;
      }

      if (parameter.Parent is not ParameterListSyntax list || list.Parent is null) yield break;
      if (_model.GetDeclaredSymbol(list.Parent) is not IMethodSymbol owner) yield break;
      var index = list.Parameters.IndexOf(parameter);
      foreach (var call in _root.DescendantNodes().OfType<InvocationExpressionSyntax>())
      {
        if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol called
          || !SymbolEqualityComparer.Default.Equals(called.OriginalDefinition, owner)) continue;
        var arguments = call.ArgumentList.Arguments;
        var argument = arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == parameter.Identifier.ValueText)
          ?? (index < arguments.Count && arguments[index].NameColon is null ? arguments[index] : null);
        if (argument is not null) yield return argument.Expression;
      }
    }

    /// <summary>What a lambda or a function body evaluates to; returns of nested functions are not its own.</summary>
    private static IEnumerable<ExpressionSyntax> ResultsOf(SyntaxNode body) => body is ExpressionSyntax expression
      ? new[] { expression }
      : body.DescendantNodes(node => node == body || node is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
        .OfType<ReturnStatementSyntax>()
        .Where(statement => statement.Expression is not null)
        .Select(statement => statement.Expression!);

    // Open modes.

    private static bool TakesOpenMode(IMethodSymbol method)
      => method.Parameters.Any(parameter => IsType(parameter.Type as INamedTypeSymbol, DatabaseNamespace, "OpenMode"));

    /// <summary>Read or Write for a call that opens an object, Unknown for a mode that is computed, null for any other call.</summary>
    private Origin? OpenModeOf(InvocationExpressionSyntax call)
    {
      if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || !TakesOpenMode(method)) return null;
      // The script's own helper with a mode parameter is looked at from inside.
      foreach (var argument in call.ArgumentList.Arguments)
      {
        if (!IsType(_model.GetTypeInfo(argument.Expression).Type as INamedTypeSymbol, DatabaseNamespace, "OpenMode")) continue;
        return _model.GetSymbolInfo(Unwrap(argument.Expression)).Symbol is IFieldSymbol field
          ? field.Name switch { "ForRead" => Origin.Read, "ForWrite" => Origin.Write, _ => Origin.Unknown }
          : Origin.Unknown;
      }
      return Origin.Unknown;
    }

    /// <summary>The object id of a call that opens an object: the first argument, or the id it is called on.</summary>
    private ExpressionSyntax? IdOf(InvocationExpressionSyntax call)
    {
      var first = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
      if (first is not null && IsType(_model.GetTypeInfo(first).Type as INamedTypeSymbol, DatabaseNamespace, "ObjectId")) return first;
      return NameOf(call.Expression) is { } name ? ReceiverOf(name) : null;
    }

    // Syntax helpers.

    private static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
      while (true)
      {
        switch (expression)
        {
          case ParenthesizedExpressionSyntax inner: expression = inner.Expression; continue;
          case CastExpressionSyntax cast: expression = cast.Expression; continue;
          case BinaryExpressionSyntax converted when converted.IsKind(SyntaxKind.AsExpression): expression = converted.Left; continue;
          case PostfixUnaryExpressionSyntax sure when sure.IsKind(SyntaxKind.SuppressNullableWarningExpression): expression = sure.Operand; continue;
          default: return expression;
        }
      }
    }

    private static SimpleNameSyntax? NameOf(ExpressionSyntax expression) => expression switch
    {
      SimpleNameSyntax name => name,
      MemberAccessExpressionSyntax access => access.Name,
      MemberBindingExpressionSyntax binding => binding.Name,
      ConditionalAccessExpressionSyntax conditional => NameOf(LastOf(conditional)),
      _ => null,
    };

    private static ExpressionSyntax LastOf(ConditionalAccessExpressionSyntax conditional)
    {
      var last = conditional.WhenNotNull;
      while (last is ConditionalAccessExpressionSyntax next) last = next.WhenNotNull;
      return last;
    }

    /// <summary>What a member is called on: "a" in a.Name and in a?.Name.</summary>
    private static ExpressionSyntax? ReceiverOf(SimpleNameSyntax name) => name.Parent switch
    {
      MemberAccessExpressionSyntax access when access.Name == name => access.Expression,
      MemberBindingExpressionSyntax binding => ConditionalReceiverOf(binding),
      _ => null,
    };

    private static ExpressionSyntax? ConditionalReceiverOf(SyntaxNode binding)
    {
      for (var node = binding; node.Parent is not null; node = node.Parent)
      {
        if (node.Parent is ConditionalAccessExpressionSyntax conditional && conditional.WhenNotNull == node) return conditional.Expression;
      }
      return null;
    }

    // Symbol helpers.

    /// <summary>
    /// A variable of this script: a local, a parameter, or one at the top of
    /// the script, which is a field of the script class. The globals are not.
    /// </summary>
    private bool IsVariable(ISymbol symbol)
      => (symbol is ILocalSymbol or IParameterSymbol || symbol is IFieldSymbol { ContainingType.IsScriptClass: true })
        && symbol.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == _root.SyntaxTree);

    private static bool IsCivil(INamedTypeSymbol? type) => InNamespace(type, CivilNamespace);

    private static bool InNamespace(INamedTypeSymbol? type, string root)
    {
      var name = type?.OriginalDefinition.ContainingNamespace?.ToDisplayString();
      return name is not null && (name == root || name.StartsWith(root + ".", StringComparison.Ordinal));
    }

    private bool IsDocument(ExpressionSyntax source)
      => IsType(_model.GetTypeInfo(source).Type as INamedTypeSymbol, CivilNamespace + ".ApplicationServices", "CivilDocument");

    /// <summary>An array or a collection class of the framework: it holds what the script put in.</summary>
    private static bool IsList(ITypeSymbol? type) => type is IArrayTypeSymbol
      || type is INamedTypeSymbol named && InNamespace(named, "System.Collections");

    private static bool IsType(INamedTypeSymbol? type, string containingNamespace, string name)
      => type is not null && type.Name == name && type.ContainingNamespace?.ToDisplayString() == containingNamespace;

    private static bool IsDatabaseObject(ITypeSymbol? type)
    {
      for (var current = type; current is not null; current = current.BaseType)
      {
        if (IsType(current as INamedTypeSymbol, DatabaseNamespace, "DBObject")) return true;
      }
      return false;
    }

    private static bool IsChangingName(string name)
    {
      if (name.Length == 0 || !char.IsAsciiLetterUpper(name[0])) return false;
      var end = 1;
      while (end < name.Length && !char.IsUpper(name[end])) end++;
      return ChangingWords.Contains(name[..end]) || ChangingNames.Contains(name);
    }

    private static Finding Found(Rule rule, ISymbol member, SyntaxNode at)
      => new(rule, ScriptSandbox.DisplayName(member), at.GetLocation().GetLineSpan().StartLinePosition.Line + 1);
  }
}
