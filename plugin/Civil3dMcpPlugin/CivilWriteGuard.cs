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
/// - A few settings stay in the open drawing after the rollback however their
///   object was opened (<see cref="KeptSettings"/>).
///
/// A query is refused every change of Civil 3D data. A preview and a write are
/// refused only what is certain: a change through an object the script opened
/// ForRead and had not opened for write by then, and in a preview one of those
/// settings. Where an object comes from is
/// followed through variables, casts, patterns, LINQ and the script's own
/// functions; when it cannot be told, a preview gets a note and runs. A change
/// inside a function is judged once for each way it is called, as if the
/// function were written out there.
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
  internal enum Rule { QueryChange, OpenedForRead, KeptSetting, NeedsWrite, OwnTransaction, Commit, Save }

  internal sealed record Finding(Rule Rule, string Name, int Line);

  /// <summary>
  /// What the guard found in one script; <see cref="Refused"/> is the first
  /// refusal, <see cref="Unsure"/> is what may stay, for a note. <see cref="Failure"/>
  /// says that a part of the check broke, so the rest is not to be relied on.
  /// </summary>
  internal sealed record Report(Finding? Refused, IReadOnlyList<Finding> Unsure, string? Failure = null);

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
  /// When a function does it to its own parameter, it holds only inside that
  /// function (Within), and each use of the function is one more of these about
  /// what is handed to it there: Inner is the one inside, and Certain is false
  /// when the function may not get to it. Exact tells that Held is the object
  /// itself, Open that it may be any object: nothing is known of its source.
  /// </summary>
  private sealed record AccessChange(
    SyntaxNode Call, ExpressionSyntax Held, bool Exact, Dictionary<ISymbol, bool> Holders, bool ById, bool Down, bool Certain, bool Open,
    IReadOnlyList<ExpressionSyntax> OpenedBy, SyntaxNode? Within, AccessChange? Inner);

  /// <summary>
  /// A place where a statement takes effect: itself, or the use of the function
  /// it is in. Certain is false when the function may not get to it, or is
  /// stored or passed on to run later, if at all. About are the variables it is
  /// done to: a loop over them reaches each one.
  /// </summary>
  private readonly record struct Place(SyntaxNode Function, SyntaxNode Node, bool Certain, IReadOnlyCollection<ISymbol> About);

  private const string CivilNamespace = "Autodesk.Civil";
  private const string DatabaseNamespace = "Autodesk.AutoCAD.DatabaseServices";
  private const string SettingsNamespace = CivilNamespace + ".Settings";
  private const int MaxDepth = 24;
  private const int MaxSteps = 4_000;
  private const int MaxWays = 256;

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

  /// <summary>
  /// Settings that kept a new value in the open drawing after a preview, set
  /// through an object open for write (Civil 3D 2025.2.6, found by
  /// scripts/live-checks/preview-survivors.mjs). Lines and curves were tried;
  /// spirals and sub-entities have the same two names.
  /// </summary>
  private static readonly HashSet<string> KeptSettings = new(StringComparer.Ordinal)
  {
    "AppliedAssemblySetting.MODAlongCurves", "AppliedAssemblySetting.MODAlongTargetCurves", "SampleLine.LockToStation",
    "AlignmentLine.CurveGroupIndex", "AlignmentLine.CurveGroupSubEntityIndex",
    "AlignmentArc.CurveGroupIndex", "AlignmentArc.CurveGroupSubEntityIndex",
    "AlignmentSpiral.CurveGroupIndex", "AlignmentSpiral.CurveGroupSubEntityIndex",
    "AlignmentSubEntity.CurveGroupIndex", "AlignmentSubEntity.CurveGroupSubEntityIndex",
  };

  /// <summary>
  /// What Civil 3D 2025 can only read through an object open for write: on one
  /// open for read it has ended with a fatal eNotOpenForWrite. A query may not
  /// use them at all (<see cref="ScriptSandbox"/>).
  /// </summary>
  private static readonly HashSet<string> NeedsWriteToRead = new(StringComparer.Ordinal)
  {
    "SampleLineGroup.GetSectionSources", "Point.IsHidden",
  };

  /// <summary>First words of the methods that make something new, which a rollback takes away with its settings.</summary>
  private static readonly HashSet<string> MakingWords = new(StringComparer.Ordinal) { "Add", "Copy", "Create", "Import", "Insert", "Paste", "Split" };

  /// <summary>Methods of a sequence that hand on every item as it is; OfType leaves some out, Select makes others.</summary>
  private static readonly HashSet<string> KeepsItems = new(StringComparer.Ordinal)
  {
    "Append", "AsEnumerable", "AsReadOnly", "Cast", "Concat", "Distinct", "Order", "OrderBy", "OrderByDescending",
    "OrderDescending", "Prepend", "Reverse", "ThenBy", "ThenByDescending", "ToArray", "ToHashSet", "ToList", "Union",
  };

  /// <summary>LINQ methods that go over every item when their result is read to its end.</summary>
  private static readonly HashSet<string> PassesOn = new(StringComparer.Ordinal)
  {
    "Append", "AsEnumerable", "Cast", "Concat", "Distinct", "GroupBy", "OfType", "OrderBy", "OrderByDescending",
    "Prepend", "Reverse", "Select", "SelectMany", "ThenBy", "ThenByDescending", "Union", "Where",
  };

  /// <summary>LINQ methods that read a sequence to its end; First or Any stop early, Count may not read it at all.</summary>
  private static readonly HashSet<string> ReadsAll = new(StringComparer.Ordinal)
  {
    "Aggregate", "Average", "Max", "Min", "Sum", "ToArray", "ToDictionary", "ToHashSet", "ToList", "ToLookup",
  };

  // Methods that "using", "foreach", "var (a, b) = x" and "new() { a, b }" call without naming them.
  private static readonly HashSet<string> RunsByItself = new(StringComparer.Ordinal)
  {
    "Dispose", "GetEnumerator", "MoveNext", "Deconstruct", "Add", "GetAwaiter", "Slice",
  };

  /// <summary>Methods that put an item into a list.</summary>
  private static readonly HashSet<string> PutsIn = new(StringComparer.Ordinal)
  {
    "Add", "AddAfter", "AddBefore", "AddFirst", "AddLast", "AddOrUpdate", "AddRange", "Enqueue", "GetOrAdd", "Insert", "InsertRange",
    "Push", "TryAdd", "UnionWith",
  };

  /// <summary>Methods after which a list may no longer hold what was put in.</summary>
  private static readonly HashSet<string> TakesOut = new(StringComparer.Ordinal)
  {
    "Clear", "Dequeue", "ExceptWith", "IntersectWith", "Pop", "Remove", "RemoveAll", "RemoveAt", "RemoveFirst", "RemoveLast",
    "RemoveRange", "RemoveWhere", "SymmetricExceptWith", "TryDequeue", "TryPop",
  };

  /// <summary>More methods of a list or its enumerator after which an index or Current can mean another item.</summary>
  private static readonly HashSet<string> Reorders = new(StringComparer.Ordinal) { "MoveNext", "Reset", "Reverse", "Sort" };

  /// <summary>Methods that change a list they are handed: Array.Fill(items, x), other.CopyTo(items).</summary>
  private static readonly HashSet<string> WritesInto = new(StringComparer.Ordinal) { "ConstrainedCopy", "Copy", "CopyTo", "Fill", "Reverse", "Sort" };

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
      Rule.KeptSetting =>
        $"Script blocked in a preview: Civil 3D keeps a new value of {place} in the open drawing after the preview is " +
        "taken back. Leave it out of the preview and return the planned value instead; the real call may set it.",
      Rule.NeedsWrite =>
        $"Script blocked: {place} is read through an object the script opened with OpenMode.ForRead. Civil 3D 2025 " +
        "has closed with a fatal eNotOpenForWrite there. Open the object with OpenMode.ForWrite; with preview: true nothing is kept.",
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
  /// open mode the check could not tell, or a setting that stays unless the
  /// object is new; one of each.
  /// </summary>
  internal static IEnumerable<ApiNote> PreviewNotes(Compilation compilation)
    => Inspect(compilation, ScriptCallKind.Preview).Unsure
      .DistinctBy(found => found.Rule)
      .Select(found => found.Rule == Rule.KeptSetting
        ? new ApiNote(
          "preview-kept-setting",
          found.Name,
          found.Line,
          "field",
          "Civil 3D keeps a new value of this setting in the open drawing after a preview, unless the preview also made " +
            "the object. Read the value back before the real call.",
          "writing")
        : new ApiNote(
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
    private readonly Dictionary<object, IReadOnlyList<Place>> _places = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, IReadOnlyList<SyntaxNode>> _uses = new();
    private readonly Dictionary<AccessChange, HashSet<ISymbol>> _reach = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, HashSet<SyntaxNode>> _callers = new();
    /// <summary>The lists that are kept in several variables; for each variable, all that may hold the same list.</summary>
    private readonly Dictionary<ISymbol, HashSet<ISymbol>> _sameLists = new(SymbolEqualityComparer.Default);
    /// <summary>The members of classes that run where their name does not stand.</summary>
    private readonly HashSet<SyntaxNode> _unseen = new();
    private bool? _unseenSets;
    private bool? _makesObjects;
    /// <summary>For each name the script declares, all names that statements connect it with.</summary>
    private Dictionary<ISymbol, HashSet<ISymbol>>? _together;
    private readonly Dictionary<ExpressionSyntax, IReadOnlyList<HashSet<ISymbol>?>> _groups = new();
    private IReadOnlyList<(ExpressionSyntax Tuple, string Part, ExpressionSyntax? Value)>? _partsSet;
    private readonly HashSet<ExpressionSyntax> _partsFollowed = new();
    /// <summary>Whether what is followed may have been set by another call than the one on the way.</summary>
    private bool _anyCall;
    /// <summary>The functions that run themselves again; for each, whether every round gets the same objects.</summary>
    private readonly Dictionary<SyntaxNode, bool> _recursive = new();
    /// <summary>Upgraded variables of which one of several earlier values may be meant.</summary>
    private readonly HashSet<ExpressionSyntax> _several = new();
    private readonly Dictionary<SyntaxNode, bool> _jumps = new();
    private readonly Dictionary<ExpressionSyntax, IReadOnlyList<(ExpressionSyntax List, string? Item)>> _idPlaces = new();
    private int _steps;
    private string? _failure;
    /// <summary>The change being judged; null while a source is followed for another reason.</summary>
    private SyntaxNode? _at;
    /// <summary>The way the change is reached: for each function around it, the use of that function.</summary>
    private Dictionary<SyntaxNode, SyntaxNode> _way = new();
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
      _uses.Clear();
      _reach.Clear();
      _callers.Clear();
      _unseen.Clear();
      _unseen.UnionWith(_root.DescendantNodes().Where(IsUnseen));
      _unseenSets = null;
      _makesObjects = null;
      CollectSameLists();
      _recursive.Clear();
      var found = new List<(SyntaxNode Call, ExpressionSyntax Held, bool ById, bool Down)>();
      foreach (var call in _root.DescendantNodes().OfType<InvocationExpressionSyntax>())
      {
        if (NameOf(call.Expression) is not { } name) continue;
        var down = name.Identifier.ValueText is "DowngradeOpen" or "DowngradeToNotify";
        var byId = !down && !IsUpgrade(name);
        var held = !byId ? ReceiverOf(name) : OpenModeOf(call) == Origin.Write ? IdOf(call) : null;
        if (held is not null) found.Add((call, held, byId, down));
      }
      foreach (var (call, held, byId, down) in found)
      {
        var holders = new Dictionary<ISymbol, bool>(SymbolEqualityComparer.Default);
        CollectHolders(held, holders, true, call, 0);
        AddAccessChange(new AccessChange(call, held, true, holders, byId, down, true, false,
          byId ? Array.Empty<ExpressionSyntax>() : SourcesOf(held), null, null), new HashSet<SyntaxNode>());
      }
      _places.Clear();
      foreach (var function in _root.DescendantNodes().Where(IsFunction))
      {
        if (CallersOf(function).Contains(function)) _recursive[function] = GetsTheSameAgain(function);
      }
    }

    private void CollectSameLists()
    {
      _sameLists.Clear();
      foreach (var name in _root.DescendantNodes().OfType<IdentifierNameSyntax>())
      {
        if (_model.GetSymbolInfo(name).Symbol is not { } list || !IsVariable(list) || !IsList(TypeOf(list))) continue;
        foreach (var other in HoldersAfter(name, new HashSet<SyntaxNode>()))
        {
          if (other is null || !IsVariable(other) || !IsList(TypeOf(other)) || SameLists(list).Contains(other, SymbolEqualityComparer.Default)) continue;
          var same = SameLists(list).Concat(SameLists(other)).ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
          foreach (var symbol in same) _sameLists[symbol] = same;
        }
      }
    }

    /// <summary>
    /// The variables that may hold a list, or a list in it, after the place
    /// where it stands: "b = a", "b = c ? a : d", "foreach (var b in new[] { a })",
    /// "a.TryGetValue(key, out b)", an argument, a result of a function.
    /// </summary>
    private IEnumerable<ISymbol?> HoldersAfter(SyntaxNode node, HashSet<SyntaxNode> passed)
    {
      while (passed.Add(node) && node.Parent is { } parent)
      {
        switch (parent)
        {
          case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }:
            return new[] { _model.GetDeclaredSymbol(declarator) };
          case ForEachStatementSyntax loop when loop.Expression == node:
            return new[] { _model.GetDeclaredSymbol(loop) };
          case ForEachVariableStatementSyntax loop when loop.Expression == node:
            return loop.Variable.DescendantNodesAndSelf().Select(item => item is SingleVariableDesignationSyntax own ? _model.GetDeclaredSymbol(own) : _model.GetSymbolInfo(item).Symbol).ToList();
          case AssignmentExpressionSyntax set when set.Right == node:
            return set.Left.DescendantNodesAndSelf().Select(item => item is SingleVariableDesignationSyntax own ? _model.GetDeclaredSymbol(own) : _model.GetSymbolInfo(item).Symbol)
              .Concat(HoldersAfter(set, passed)).ToList();
          case ArgumentSyntax { Parent: not TupleExpressionSyntax } argument:
            return new[] { ParameterOf(argument) };
          case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access when access.Expression == node:
            var handed = call.ArgumentList.Arguments.SelectMany(argument => argument.Expression switch
            {
              DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax own } => new[] { _model.GetDeclaredSymbol(own) },
              // groups.Values.ToList().ForEach(list => list.Add(x))
              AnonymousFunctionExpressionSyntax lambda => (_model.GetSymbolInfo(lambda).Symbol as IMethodSymbol)?.Parameters.Cast<ISymbol?>() ?? Array.Empty<ISymbol?>(),
              _ => argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) ? new[] { _model.GetSymbolInfo(argument.Expression).Symbol } : Array.Empty<ISymbol?>(),
            });
            return (HandsListOn(access, call) ? handed.Concat(HoldersAfter(call, passed)) : handed).ToList();
          case ReturnStatementSyntax or ArrowExpressionClauseSyntax or LambdaExpressionSyntax:
            var function = FunctionOf(node);
            return function == _root ? Array.Empty<ISymbol?>() : UsesOf(function).OfType<InvocationExpressionSyntax>().SelectMany(call => HoldersAfter(call, passed)).ToList();
          case ConditionalExpressionSyntax choice when choice.Condition == node:
          case MemberAccessExpressionSyntax or ElementAccessExpressionSyntax when !IsList(_model.GetTypeInfo(parent).Type):
          case StatementSyntax:
            return Array.Empty<ISymbol?>();
          default:
            node = parent;
            break;
        }
      }
      return Array.Empty<ISymbol?>();
    }

    /// <summary>
    /// All variables that may hold the same list. They need not: a function
    /// called for two lists connects both. So this may only add a doubt.
    /// </summary>
    private IEnumerable<ISymbol> SameLists(ISymbol list) => _sameLists.TryGetValue(list, out var same) ? same : new[] { list };

    /// <summary>One change of the open mode, and the same about what is handed over at each use of the function it is in.</summary>
    private void AddAccessChange(AccessChange change, HashSet<SyntaxNode> passed)
    {
      if (_accessChanges.Count >= MaxSteps)
      {
        _failure ??= "too many calls that open an object for write";
        return;
      }
      var owners = change.Holders.Keys.OfType<IParameterSymbol>().Select(parameter => (Parameter: parameter, Function: OwnFunctionOf(parameter))).ToList();
      var function = change.Call.Ancestors().FirstOrDefault(node => owners.Any(owner => owner.Function == node));
      var open = change.Open || UnseenAround(change.Call) is not null || change.Holders.Keys.Any(IsOwnMember) || owners.Any(owner => owner.Function is null && ValuesOf(owner.Parameter).Count == 0)
        || change.Holders.Keys.Any(holder => ValuesOf(holder).Any(value => value.Part == Elsewhere && value.Expression is not InvocationExpressionSyntax))
        || change.Held.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
          .Any(call => _model.GetSymbolInfo(call).Symbol is IMethodSymbol { MethodKind: MethodKind.DelegateInvoke });
      open |= change.Down && change.OpenedBy.Any(source => source is not (LiteralExpressionSyntax or BaseObjectCreationExpressionSyntax)
        && !(source is InvocationExpressionSyntax opened && OpenModeOf(opened) is not null));
      change = change with { Within = function, Open = open };
      _accessChanges.Add(change);
      if (function is null || !passed.Add(function)) return;

      var parameters = owners.Where(owner => owner.Function == function).Select(owner => owner.Parameter).ToList();
      // Places outside the function are needed here, and what is opened in both branches is known only now.
      _places.Clear();
      var places = PlacesOf(change with { Within = null });
      foreach (var use in UsesOf(function))
      {
        var given = parameters.SelectMany(parameter => ArgumentsAt(use, parameter), (parameter, argument) => (parameter, argument)).ToList();
        var holders = change.Holders.Where(holder => !parameters.Contains(holder.Key, SymbolEqualityComparer.Default))
          .ToDictionary(holder => holder.Key, holder => holder.Value, (IEqualityComparer<ISymbol>)SymbolEqualityComparer.Default);
        foreach (var (parameter, argument) in given) CollectHolders(argument, holders, change.Holders[parameter] && !SetTo(parameter).Any(), use, 0);
        var isParameter = given.Count == 1 && !SetTo(given[0].parameter).Any() && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(Unwrap(change.Held)).Symbol, given[0].parameter);
        AddAccessChange(change with
        {
          Call = use,
          Held = given.Count == 1 ? given[0].argument : change.Held,
          Exact = change.Exact && isParameter && use is InvocationExpressionSyntax && !given[0].parameter.IsParams
            && !given[0].argument.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(name => _model.GetSymbolInfo(name).Symbol is { } symbol
              && (IsVariable(symbol) || IsOwnMember(symbol)) && IsReplacedInCall(symbol, name, use)),
          Holders = holders,
          Certain = change.Certain && places.Any(place => place.Node == use && place.Certain),
          OpenedBy = !change.ById ? given.SelectMany(item => SourcesOf(item.argument)).ToList() : change.OpenedBy,
          Inner = change,
          // Handed on in a way that does not show for what it runs.
          Open = given.Count == 0,
        }, passed);
      }
      passed.Remove(function);
    }

    private static bool IsUpgrade(SimpleNameSyntax name) => name.Identifier.ValueText is "UpgradeOpen" or "UpgradeFromNotify";

    /// <summary>
    /// The variables an expression is made of, and those they were set from;
    /// each with whether the expression means all of it at that place. Inside
    /// a function of the script its parameter ends the search.
    /// </summary>
    private void CollectHolders(ExpressionSyntax expression, Dictionary<ISymbol, bool> into, bool whole, SyntaxNode at, int depth)
    {
      if (depth > MaxDepth) return;
      foreach (var name in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
      {
        var symbol = _model.GetSymbolInfo(name).Symbol;
        // "Line.UpgradeOpen()" in a method of a class: the object is known, its variable is not.
        if (symbol is not null && IsOwnMember(symbol) && StandsAlone(name)) into.TryAdd(symbol, false);
        if (symbol is null || !IsVariable(symbol)) continue;
        // "b = a; a = other; b.UpgradeOpen()": what a stands for by then is another object.
        // "Up(p, p = other)", or "p = other" in Up: the call got the object p stood for before.
        var all = whole && MeansAllOf(name, expression) && !(depth > 0 ? IsReplacedBetween(symbol, name, at) : IsReplacedInCall(symbol, name, at));
        if (into.TryGetValue(symbol, out var known) && (known || !all)) continue;
        into[symbol] = all;
        // "t.Item1 = other; t.Item1.UpgradeOpen()": the other object is meant as well.
        foreach (var set in PartsSet())
        {
          if (set.Value is not null && RootOf(set.Tuple) is { } root && SameLists(symbol).Contains(root, SymbolEqualityComparer.Default)) CollectHolders(set.Value, into, false, at, depth + 1);
        }
        if (symbol is IParameterSymbol parameter && OwnFunctionOf(parameter) is { } function)
        {
          // Outside its function, what a function has put into a list is any of its arguments.
          foreach (var value in function.Span.Contains(at.Span) ? SetTo(parameter) : ValuesOf(parameter)) CollectHolders(value.Expression, into, false, at, depth + 1);
          continue;
        }
        var isList = IsList(TypeOf(symbol));
        var one = !HasSeveralValues(symbol) && !(isList && LosesItems(symbol));
        foreach (var value in ValuesOf(symbol))
        {
          var (source, meant) = value.Part is not { } part ? (value.Expression, true)
            : Unwrap(value.Expression) is TupleExpressionSyntax tuple && part >= 0 && part < tuple.Arguments.Count ? (tuple.Arguments[part].Expression, true)
            : (value.Expression, false);
          // What is put into a list later, or perhaps not at all, is not in it here.
          if (isList && PutBy(source) is { } put) meant = meant && all && one && IsPutInto(put, symbol) && IsPutBefore(put, source, at);
          CollectHolders(source, into, all && one && meant, at, depth + 1);
        }
      }
      // What a function of the script hands back may be any of its results.
      foreach (var call in expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
      {
        if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || BodyOf(method) is not { } body || !into.TryAdd(method.OriginalDefinition, false)) continue;
        foreach (var result in ResultsOf(body)) CollectHolders(result, into, false, at, depth + 1);
      }
    }

    /// <summary>Whether something is put into the list by this very name, not by another one that may mean another list.</summary>
    private bool IsPutInto(SyntaxNode put, ISymbol list)
    {
      var target = put switch
      {
        InvocationExpressionSyntax call => NameOf(call.Expression) is { } name ? ReceiverOf(name) : null,
        AssignmentExpressionSyntax set => set.Left,
        _ => null,
      };
      return target is null || SymbolEqualityComparer.Default.Equals(RootOf(target), list);
    }

    /// <summary>Whether something is in a list by the time of the statement, on every way that one is reached.</summary>
    private bool IsPutBefore(SyntaxNode put, ExpressionSyntax value, SyntaxNode at)
    {
      var ways = WaysTo(at);
      var firsts = PlacesOf(put, SymbolsOf(value), true, null);
      return ways.Count < MaxWays && ways.All(way => Compare(firsts, PlacesOnWay(at, way), null) == Earlier.Yes);
    }

    /// <summary>
    /// Whether a variable may be set to something else after it is read at one
    /// place and before the other place, or by the function that is called there.
    /// </summary>
    private bool IsReplacedBetween(ISymbol symbol, SyntaxNode read, SyntaxNode then)
      => _root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == symbol.Name
        && SetHere(name) is not null
        && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(name).Symbol, symbol)
        && PlacesOf(name) is var places
        && Compare(PlacesOf(read), places, null) != Earlier.No
        && (places.Any(place => place.Node == then) || Compare(places, PlacesOf(then), null) != Earlier.No));

    /// <summary>
    /// Whether a variable that is an argument of a call may be set to something
    /// else by an argument after it, or by the called function: that one got the
    /// object the variable stood for before.
    /// </summary>
    private bool IsReplacedInCall(ISymbol symbol, SyntaxNode argument, SyntaxNode call)
      => call.Span.Contains(argument.Span) && _root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == symbol.Name
        && IsSetAt(name)
        && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(name).Symbol, symbol)
        && (PlacesOf(name).Any(place => place.Node == call || call.Span.Contains(place.Node.Span) && place.Node.SpanStart > argument.SpanStart)
          || name.FirstAncestorOrSelf<ArgumentSyntax>() is { } passed && passed.Parent?.Parent == call && !passed.RefKindKeyword.IsKind(SyntaxKind.None)));

    /// <summary>
    /// Whether a variable stands for another object at another time: it is set
    /// in several places, or in a loop it was declared outside of. Items put
    /// into a list do not count.
    /// </summary>
    private bool HasSeveralValues(ISymbol symbol)
    {
      var isList = IsList(TypeOf(symbol));
      var values = ValuesOf(symbol).Select(value => value.Expression)
        .Where(value => value is not (LiteralExpressionSyntax or DefaultExpressionSyntax) && !(isList && PutBy(value) is InvocationExpressionSyntax)).ToList();
      return values.Count > 1 || _root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == symbol.Name
        && SetHere(name) is { } set && set.Expression is not (LiteralExpressionSyntax or DefaultExpressionSyntax)
        && name.Ancestors().Any(node => IsLoop(node) && !symbol.DeclaringSyntaxReferences.Any(declared => node.Span.Contains(declared.Span)))
        && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(name).Symbol, symbol));
    }

    /// <summary>The call or assignment that puts this expression into a list: list.Add(x), list[i] = x.</summary>
    private static SyntaxNode? PutBy(ExpressionSyntax expression) => expression.Parent switch
    {
      ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } => call,
      AssignmentExpressionSyntax set when set.Right == expression => set,
      _ => null,
    };

    /// <summary>The call that writes into a list it is handed.</summary>
    private InvocationExpressionSyntax? WriterOf(ExpressionSyntax list)
      => list.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } argument && NameOf(call.Expression) is { } name
        && WritesInto.Contains(name.Identifier.ValueText) && !IsOnlyRead(argument, call) ? call : null;

    /// <summary>Whether a method only reads an argument: Enumerable.Reverse(items), the first one of Array.Copy, or sourceArray by name.</summary>
    private bool IsOnlyRead(ArgumentSyntax argument, InvocationExpressionSyntax call)
      => _model.GetSymbolInfo(call).Symbol is IMethodSymbol method && (method.ContainingNamespace?.ToDisplayString() == "System.Linq"
        || method.ContainingType.SpecialType == SpecialType.System_Array
          && (argument.NameColon?.Name.Identifier.ValueText ?? method.Parameters.ElementAtOrDefault(call.ArgumentList.Arguments.IndexOf(argument))?.Name) == "sourceArray");

    /// <summary>Whether something is taken out of a list or put in the place of another item anywhere.</summary>
    private bool LosesItems(ISymbol list)
      => _root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => SameLists(list).Any(same => same.Name == name.Identifier.ValueText)
        && name.Parent switch
        {
          MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } member => member.Expression == name && TakesOut.Contains(member.Name.Identifier.ValueText),
          ElementAccessExpressionSyntax item => item.Expression == name && AssignedTo(item) is not null,
          ArgumentSyntax => WriterOf(name) is not null,
          _ => false,
        }
        && _model.GetSymbolInfo(name).Symbol is { } symbol && SameLists(list).Contains(symbol, SymbolEqualityComparer.Default));

    /// <summary>
    /// Whether the expression stands for everything the name in it holds: the
    /// object itself, a list with it, or a sequence that hands on every item.
    /// One item, one part of a tuple or one of two alternatives is not all.
    /// </summary>
    private bool MeansAllOf(SyntaxNode name, SyntaxNode expression)
    {
      for (var node = name; node != expression && node.Parent is { } parent; node = parent)
      {
        var all = parent switch
        {
          ParenthesizedExpressionSyntax or CastExpressionSyntax or InitializerExpressionSyntax or ArrayCreationExpressionSyntax
            or ImplicitArrayCreationExpressionSyntax or ArgumentSyntax or ArgumentListSyntax => true,
          BinaryExpressionSyntax converted => converted.IsKind(SyntaxKind.AsExpression),
          PostfixUnaryExpressionSyntax sure => sure.IsKind(SyntaxKind.SuppressNullableWarningExpression),
          AssignmentExpressionSyntax set => set.Right == node,
          BaseObjectCreationExpressionSyntax creation => IsList(_model.GetTypeInfo(creation).Type),
          MemberAccessExpressionSyntax access => access.Expression == node && (access.Parent is InvocationExpressionSyntax
            || access.Name.Identifier.ValueText == "Values" && IsList(_model.GetTypeInfo(node).Type)),
          InvocationExpressionSyntax call => KeepsEveryItem(call, name),
          // [a, ..b]: these types are missing in the Roslyn of Civil 3D 2025.
          _ => parent.GetType().Name is "CollectionExpressionSyntax" or "ExpressionElementSyntax" or "SpreadElementSyntax",
        };
        if (!all) return false;
      }
      return true;
    }

    private bool KeepsEveryItem(InvocationExpressionSyntax call, SyntaxNode name)
    {
      if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method) return false;
      var isLinq = method.ContainingNamespace?.ToDisplayString() == "System.Linq";
      return method.Name switch
      {
        // Only what is of that type by its declaration surely passes the filter.
        "OfType" => isLinq && ItemTypeOf(_model.GetTypeInfo(name).Type) is { } item
          && _compilation.ClassifyConversion(item, method.TypeArguments[0]) is { IsImplicit: true, IsUserDefined: false },
        // Select(x => { x.UpgradeOpen(); return x; }) hands on the items themselves.
        "Select" => isLinq && call.ArgumentList.Arguments.LastOrDefault()?.Expression is LambdaExpressionSyntax lambda
          && FirstParameterOf(lambda) is { } own && ResultsOf(lambda.Body).All(result => Unwrap(result) is IdentifierNameSyntax same && same.Identifier.ValueText == own),
        // A comparer of the script's own may take two objects for one.
        _ => KeepsItems.Contains(method.Name) && (isLinq || IsList(method.ContainingType))
          && !method.Parameters.Any(parameter => parameter.Type.Name == "IEqualityComparer"),
      };
    }

    private static string? FirstParameterOf(LambdaExpressionSyntax lambda) => lambda switch
    {
      SimpleLambdaExpressionSyntax simple => simple.Parameter.Identifier.ValueText,
      ParenthesizedLambdaExpressionSyntax full => full.ParameterList.Parameters.FirstOrDefault()?.Identifier.ValueText,
      _ => null,
    };

    /// <summary>What a list or sequence holds by its declaration; any other type is the item itself.</summary>
    private static ITypeSymbol? ItemTypeOf(ITypeSymbol? type) => type switch
    {
      IArrayTypeSymbol array => array.ElementType,
      INamedTypeSymbol named when named.AllInterfaces.Append(named)
        .FirstOrDefault(item => item.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T) is { } sequence => sequence.TypeArguments[0],
      _ => type,
    };

    private Finding? InspectName(SimpleNameSyntax name, List<Finding> unknown)
    {
      var text = name.Identifier.ValueText;
      if (text == "Commit") return InspectCommit(name);
      if (text is "GetObject" or "Open") return InspectOwnTransaction(name);
      if (IsUpgrade(name)) return InspectOwnUpgrade(name);
      if (text is "Save" or "SaveAs" or "CloseAndSave") return InspectSave(name);
      if (text is "GetSectionSources" or "IsHidden") return InspectReadForWrite(name);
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

    /// <summary>
    /// A read that needs write access, through an object that is certainly open
    /// for read. Nothing is noted where that cannot be told: a note comes with
    /// the reply, too late for a Civil 3D that has ended.
    /// </summary>
    private Finding? InspectReadForWrite(SimpleNameSyntax name)
    {
      if (_kind == ScriptCallKind.Query || (AskedInPattern(name) ?? ReceiverOf(name)) is not { } receiver
        || _model.GetSymbolInfo(name).Symbol is not { } member || !IsCivil(member.ContainingType)
        || !NeedsWriteToRead.Contains(member.ContainingType.Name + "." + member.Name))
      {
        return null;
      }
      _at = name;
      try
      {
        return OriginAt(receiver, name) == Origin.Read ? Found(Rule.NeedsWrite, member, name) : null;
      }
      finally
      {
        _at = null;
      }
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
      if (member.ContainingType.IsValueType) return null;
      _at = at;
      try
      {
        var origin = receiver is null ? Origin.Unknown : OriginAt(receiver, at);
        if (origin == Origin.Fresh) return null;

        if (_kind == ScriptCallKind.Query) return Found(Rule.QueryChange, member, at);
        if (origin == Origin.Read) return Found(Rule.OpenedForRead, member, at);
        if (_kind == ScriptCallKind.Preview && KeptSettings.Contains(member.ContainingType.Name + "." + member.Name))
        {
          var kept = Found(Rule.KeptSetting, member, at);
          if (!MakesObjects()) return kept;
          unknown.Add(kept);
          return null;
        }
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
      finally
      {
        _at = null;
      }
    }

    /// <summary>
    /// Whether the script makes Civil 3D objects or parts, or copies any: a
    /// setting that is changed may then belong to one that the rollback removes.
    /// </summary>
    private bool MakesObjects() => _makesObjects ??= _root.DescendantNodes().OfType<InvocationExpressionSyntax>()
      .Any(call => _model.GetSymbolInfo(call).Symbol is IMethodSymbol method
        && (method.Name.Contains("Clone", StringComparison.Ordinal)
          || MakingWords.Contains(FirstWord(method.Name)) && IsCivil(method.ContainingType)));

    /// <summary>
    /// Where the changed object comes from, over every way the change is
    /// reached. One way on which it is open for read is enough to refuse,
    /// unless the function may pass the change over on that way.
    /// </summary>
    private Origin OriginAt(ExpressionSyntax receiver, SyntaxNode at)
    {
      var again = _recursive.Count > 0 && RunsAgain(at);
      var origin = OriginOnWays(receiver, at, again);
      if (_recursive.Count == 0) return origin;
      if (again)
      {
        // The ways end before the second round. Only what is opened for write
        // where it comes from, in every round, needs no order to be right.
        _at = null;
        var opened = OriginOf(receiver);
        _at = at;
        if (opened == Origin.Fresh || opened == Origin.Write && !_accessChanges.Any(change => change.Down)) return opened;
        return origin == Origin.Read && !IsLostInRounds(down: false) ? Origin.Read : Origin.Unknown;
      }
      return origin == Origin.Read && IsLostInRounds(down: false) || origin == Origin.Write && IsLostInRounds(down: true) ? Origin.Unknown : origin;
    }

    private Origin OriginOnWays(ExpressionSyntax receiver, SyntaxNode at, bool again)
    {
      var ways = WaysTo(at);
      var origins = new HashSet<Origin>();
      try
      {
        foreach (var way in ways)
        {
          _way = way;
          var origin = IsHeldForWrite(receiver) ? Origin.Write : OriginOf(receiver);
          if (origin == Origin.Read && (ways.Count == 1 && !again || IsSureToRun(at, receiver))) return Origin.Read;
          origins.Add(origin);
        }
      }
      finally
      {
        _way = new Dictionary<SyntaxNode, SyntaxNode>();
      }
      if (again || ways.Count >= MaxWays || origins.Contains(Origin.Unknown)) return Origin.Unknown;
      if (origins.Count == 1) return origins.First();
      return origins.Contains(Origin.Read) ? Origin.Unknown : Origin.Write;
    }

    /// <summary>The ways a statement is reached; a function nobody calls is looked at by itself.</summary>
    private IReadOnlyList<Dictionary<SyntaxNode, SyntaxNode>> WaysTo(SyntaxNode node)
    {
      var ways = new List<Dictionary<SyntaxNode, SyntaxNode>>();
      CollectWays(node, new Dictionary<SyntaxNode, SyntaxNode>(), ways);
      if (ways.Count == 0) ways.Add(new Dictionary<SyntaxNode, SyntaxNode>());
      return ways;
    }

    /// <summary>Every way from the script's own text to a place in it, through the uses of the functions around it.</summary>
    private void CollectWays(SyntaxNode node, Dictionary<SyntaxNode, SyntaxNode> way, List<Dictionary<SyntaxNode, SyntaxNode>> into)
    {
      var function = FunctionOf(node);
      if (function == _root)
      {
        into.Add(new Dictionary<SyntaxNode, SyntaxNode>(way));
        return;
      }
      if (way.ContainsKey(function)) return;
      foreach (var use in UsesOf(function))
      {
        if (into.Count >= MaxWays) return;
        way[function] = use;
        CollectWays(use, way, into);
        way.Remove(function);
      }
    }

    /// <summary>The functions a function is run from, directly or through others.</summary>
    private HashSet<SyntaxNode> CallersOf(SyntaxNode function)
    {
      if (_callers.TryGetValue(function, out var known)) return known;
      var callers = new HashSet<SyntaxNode>();
      var pending = new Queue<SyntaxNode>();
      pending.Enqueue(function);
      while (pending.TryDequeue(out var next))
      {
        foreach (var use in UsesOf(next))
        {
          if (FunctionOf(use) is var caller && caller != _root && callers.Add(caller)) pending.Enqueue(caller);
        }
      }
      return _callers[function] = callers;
    }

    /// <summary>Whether a function that calls itself hands over its own parameters as they are; numbers and texts may differ.</summary>
    private bool GetsTheSameAgain(SyntaxNode function)
      => UsesOf(function).Where(use => FunctionOf(use) == function || CallersOf(FunctionOf(use)).Contains(function)).All(use =>
        use is InvocationExpressionSyntax call && FunctionOf(use) == function && _model.GetSymbolInfo(call).Symbol is IMethodSymbol method
        && method.Parameters.All(parameter => parameter.Type.TypeKind == TypeKind.Enum
          || parameter.Type.SpecialType is >= SpecialType.System_Boolean and <= SpecialType.System_String
          || ArgumentsAt(use, parameter) is [var argument] && _model.GetSymbolInfo(Unwrap(argument)).Symbol is IParameterSymbol own
            && own.Name == parameter.Name && own.Ordinal == parameter.Ordinal && OwnFunctionOf(own) == function && !IsSetSomewhere(own)));

    private bool IsSetSomewhere(ISymbol variable)
      => _root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => name.Identifier.ValueText == variable.Name && IsSetAt(name)
        && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(name).Symbol, variable));

    /// <summary>
    /// Whether the change may run again in a later round of a function that
    /// calls itself, on another object or after the open mode was changed.
    /// </summary>
    private bool RunsAgain(SyntaxNode at)
      => FunctionOf(at) is var inner && inner != _root && CallersOf(inner).Append(inner).Any(function => _recursive.TryGetValue(function, out var same)
        && (!same || _accessChanges.Any(change => change.Inner is null && IsRunBy(function, change))));

    private bool IsRunBy(SyntaxNode function, AccessChange change)
      => FunctionOf(change.Call) is var inner && inner != _root && (inner == function || CallersOf(inner).Contains(function));

    /// <summary>Whether an object may be upgraded or downgraded in a later round that was not followed, as it is handed over there in another place.</summary>
    private bool IsLostInRounds(bool down)
      => _recursive.Any(function => !function.Value && _accessChanges.Any(change => change.Inner is null && change.Down == down && IsRunBy(function.Key, change)
        && change.Holders.Keys.OfType<IParameterSymbol>().Any(parameter => OwnFunctionOf(parameter) is not null)));

    /// <summary>Whether every function on the way gets to the change when it is called.</summary>
    private bool IsSureToRun(SyntaxNode at, ExpressionSyntax receiver)
    {
      var about = SymbolsOf(receiver);
      for (var node = at; ;)
      {
        var function = FunctionOf(node);
        if (function == _root || !_way.TryGetValue(function, out var use)) return true;
        if (IsSkippable(node, function, null, about) || IsCutShort(function, node)) return false;
        if (use is not InvocationExpressionSyntax && !RunsAtOnce(use)) return false;
        node = use;
        about = SymbolsOf(use);
      }
    }

    private SyntaxNode FunctionOf(SyntaxNode node) => node.Ancestors().FirstOrDefault(IsFunction) ?? _root;

    /// <summary>The function a parameter is handed over to by its own calls; null for a lambda that is passed on where it stands.</summary>
    private SyntaxNode? OwnFunctionOf(IParameterSymbol parameter)
      => parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax().Ancestors().FirstOrDefault(IsFunction) is { } function
        && !(function is AnonymousFunctionExpressionSyntax lambda && StoredIn(lambda) is null)
          ? function
          : null;

    /// <summary>
    /// Where a function is run from: its calls, and the places it is passed on
    /// by its name. A lambda is passed on where it stands; one that is kept in
    /// a variable is used where the variable is.
    /// </summary>
    private IReadOnlyList<SyntaxNode> UsesOf(SyntaxNode function)
    {
      if (_uses.TryGetValue(function, out var known)) return known;
      var uses = new List<SyntaxNode>();
      if (function is AnonymousFunctionExpressionSyntax lambda) AddUses(lambda, uses);
      else if (_model.GetDeclaredSymbol(function) is IMethodSymbol owner)
      {
        foreach (var name in _root.DescendantNodes().OfType<SimpleNameSyntax>())
        {
          if (name.Identifier.ValueText != owner.Name || _model.GetSymbolInfo(name).Symbol is not IMethodSymbol called
            || !SymbolEqualityComparer.Default.Equals((called.ReducedFrom ?? called).OriginalDefinition, owner)) continue;
          ExpressionSyntax whole = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
          if (whole.Parent is InvocationExpressionSyntax call && call.Expression == whole) uses.Add(call);
          else AddUses(whole, uses);
        }
      }
      return _uses[function] = uses;
    }

    private void AddUses(ExpressionSyntax value, List<SyntaxNode> uses)
    {
      if (StoredIn(value) is not { } variable)
      {
        uses.Add(value);
        return;
      }
      foreach (var name in _root.DescendantNodes().OfType<IdentifierNameSyntax>())
      {
        if (name.Identifier.ValueText != variable.Name || !SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(name).Symbol, variable)) continue;
        uses.Add(name.Parent switch
        {
          InvocationExpressionSyntax call when call.Expression == name => call,
          MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Invoke", Parent: InvocationExpressionSyntax call } => call,
          ConditionalAccessExpressionSyntax { WhenNotNull: InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Invoke" } } call }
            conditional when conditional.Expression == name => call,
          _ => name,
        });
      }
    }

    /// <summary>The variable a lambda or a function's name is kept in, when it never holds another one.</summary>
    private ISymbol? StoredIn(ExpressionSyntax value)
    {
      SyntaxNode node = value;
      while (node.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax) node = node.Parent;
      return node.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }
        && _model.GetDeclaredSymbol(declarator) is { } variable && ValuesOf(variable).Count == 1
          ? variable
          : null;
    }

    /// <summary>What is handed over for a parameter at one use of its function; a list's ForEach and LINQ hand over the items of the list.</summary>
    private IReadOnlyList<ExpressionSyntax> ArgumentsAt(SyntaxNode use, IParameterSymbol parameter)
    {
      if (use is not InvocationExpressionSyntax call) return ItemsFor(use, parameter) is { } items ? new[] { items } : Array.Empty<ExpressionSyntax>();
      var arguments = call.ArgumentList.Arguments;
      if (arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == parameter.Name) is { } named) return new[] { named.Expression };
      var index = parameter.Ordinal;
      // p.Up() for "void Up(this Profile x)": the first parameter stands in front.
      if (_model.GetSymbolInfo(call).Symbol is IMethodSymbol { MethodKind: MethodKind.ReducedExtension } && --index < 0)
      {
        return NameOf(call.Expression) is { } name && ReceiverOf(name) is { } receiver ? new[] { receiver } : Array.Empty<ExpressionSyntax>();
      }
      if (parameter.IsParams) return arguments.Skip(index).Select(item => item.Expression).ToList();
      return index < arguments.Count && arguments[index].NameColon is null ? new[] { arguments[index].Expression } : Array.Empty<ExpressionSyntax>();
    }

    /// <summary>
    /// The list a parameter of a function passed to a call is one item of:
    /// items.ForEach(f), Array.ForEach(items, f), a.Zip(b, f). The type
    /// parameters of the called method tell which list goes to which one; null
    /// when they do not, as for the result that Aggregate hands on.
    /// </summary>
    private ExpressionSyntax? ItemsFor(SyntaxNode passed, IParameterSymbol parameter)
    {
      if (passed.Parent is not ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list } argument
        || _model.GetSymbolInfo(call).Symbol is not IMethodSymbol method) return null;
      var whole = (method.ReducedFrom ?? method).OriginalDefinition;
      var isReduced = method.MethodKind == MethodKind.ReducedExtension;
      var taker = argument.NameColon is { } named ? whole.Parameters.FirstOrDefault(item => item.Name == named.Name.Identifier.ValueText)
        : whole.Parameters.ElementAtOrDefault(list.Arguments.IndexOf(argument) + (isReduced ? 1 : 0));
      if ((taker?.Type as INamedTypeSymbol)?.DelegateInvokeMethod is not { } run || run.Parameters.ElementAtOrDefault(parameter.Ordinal)?.Type is not { } wanted
        // Without a start value the first item goes to the first parameter, not to the second.
        || whole.Name == "Aggregate" && (parameter.Ordinal == 0 || SymbolEqualityComparer.Default.Equals(run.Parameters[0].Type, wanted))) return null;
      if (!whole.IsStatic)
      {
        return IsList(method.ContainingType) && wanted is ITypeParameterSymbol && whole.ContainingType.TypeArguments.Contains(wanted, SymbolEqualityComparer.Default)
          && NameOf(call.Expression) is { } name ? ReceiverOf(name) : null;
      }
      var givers = whole.Parameters.Where(giver => wanted is ITypeParameterSymbol ? IsListOf(giver.Type, wanted) : IsListOf(wanted, giver.Type)).ToList();
      return givers.Count == 1 ? ArgumentFor(call, givers[0], isReduced) : null;
    }

    /// <summary>Whether a type of a method's declaration is a list of the other: T[] or IEnumerable&lt;T&gt;; or, the other way round, the same list.</summary>
    private static bool IsListOf(ITypeSymbol list, ITypeSymbol item)
      => list is IArrayTypeSymbol array ? SymbolEqualityComparer.Default.Equals(array.ElementType, item)
        : list is INamedTypeSymbol { DelegateInvokeMethod: null, TypeArguments: { Length: 1 } own } && IsList(list)
          && (SymbolEqualityComparer.Default.Equals(own[0], item) || SymbolEqualityComparer.Default.Equals(list, item));

    private ExpressionSyntax? ArgumentFor(InvocationExpressionSyntax call, IParameterSymbol parameter, bool isReduced)
    {
      var arguments = call.ArgumentList.Arguments;
      if (arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == parameter.Name) is { } named) return named.Expression;
      var index = parameter.Ordinal - (isReduced ? 1 : 0);
      if (index < 0) return NameOf(call.Expression) is { } name ? ReceiverOf(name) : null;
      return index < arguments.Count && arguments[index].NameColon is null ? arguments[index].Expression : null;
    }

    private static SyntaxNode? FunctionOfParameter(IParameterSymbol parameter)
      => parameter.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax().Ancestors().FirstOrDefault(IsFunction);

    /// <summary>What a function sets its own parameter to instead of what was handed over.</summary>
    private IEnumerable<(ExpressionSyntax Expression, int? Part)> SetTo(IParameterSymbol parameter)
      => _root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => name.Identifier.ValueText == parameter.Name)
        .Select(name => (Name: name, Value: SetHere(name))).Where(set => set.Value is not null
          && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(set.Name).Symbol, parameter)).Select(set => set.Value!.Value);

    /// <summary>The part of a value that cannot be told: set by a call through "ref" or "out".</summary>
    private const int Elsewhere = -1;

    /// <summary>What a variable is set to where its name stands; null where it is only read.</summary>
    private static (ExpressionSyntax Expression, int? Part)? SetHere(IdentifierNameSyntax name) => name.Parent switch
    {
      ArgumentSyntax passed when passed.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword => (name, Elsewhere),
      _ => AssignedTo(name),
    };

    /// <summary>What a call sets a variable to that is passed by "ref" or "out": for a function of the script what it sets its parameter to.</summary>
    private IEnumerable<(ExpressionSyntax Expression, int? Part)> HandedBack(ArgumentSyntax passed)
    {
      if (ParameterOf(passed) is { } parameter) return SetTo(parameter);
      return new[] { (passed.Parent?.Parent as InvocationExpressionSyntax ?? passed.Expression, (int?)Elsewhere) };
    }

    /// <summary>What a target is set to: by "a = b", or as one of several by "(a, b) = (b, a)" and "foreach ((a, b) in pairs)".</summary>
    private static (ExpressionSyntax Expression, int? Part)? AssignedTo(ExpressionSyntax target)
    {
      var parts = new Stack<int>();
      while (target.Parent is ArgumentSyntax { Parent: TupleExpressionSyntax whole } item)
      {
        parts.Push(whole.Arguments.IndexOf(item));
        target = whole;
      }
      var value = target.Parent switch
      {
        AssignmentExpressionSyntax set when set.Left == target => set.Right,
        ForEachVariableStatementSyntax loop when loop.Variable == target => loop.Expression,
        _ => null,
      };
      if (value is null) return null;
      while (parts.Count > 0 && Unwrap(value) is TupleExpressionSyntax given && parts.Peek() < given.Arguments.Count) value = given.Arguments[parts.Pop()].Expression;
      return (value, parts.Count switch { 0 => null, 1 => parts.Pop(), _ => Elsewhere });
    }

    /// <summary>All variables something is made of, and those they were set from.</summary>
    private IReadOnlyCollection<ISymbol> SymbolsOf(SyntaxNode node)
    {
      var symbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
      var pending = new Queue<SyntaxNode>();
      pending.Enqueue(node);
      while (pending.TryDequeue(out var next))
      {
        foreach (var name in next.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
          if (_model.GetSymbolInfo(name).Symbol is not { } symbol || !IsVariable(symbol) || !symbols.Add(symbol)) continue;
          if (symbol is IParameterSymbol parameter && OwnFunctionOf(parameter) is not null) continue;
          foreach (var value in ValuesOf(symbol)) pending.Enqueue(value.Expression);
        }
      }
      return symbols;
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
          if (MeansTheSame(id) && WriteAccess(change => change.ById && change.Exact && IsSame(change.Held, id) ? true : null, null, VariablesOf(id)) == Earlier.Yes) return Origin.Write;
          return MayBeOpenedForWrite(id) ? Origin.Unknown : mode;
      }
      return _model.GetSymbolInfo(source).Symbol is { } symbol && !_several.Contains(source) && WriteAccess(symbol) == Earlier.Yes ? Origin.Write : Origin.Unknown;
    }

    // Whether an object is open for write by the time it is changed.

    private Earlier WriteAccess(ISymbol holder)
      => WriteAccess(change => change.ById ? null : change.Holders.TryGetValue(holder, out var all) ? all : change.Open ? false : null, holder, new[] { holder });

    /// <summary>
    /// Whether one of the matching calls has made the object writable when the
    /// judged change runs. A match is true for the object itself and false for
    /// one of several it may be. A downgrade or another value for the variable
    /// in between leaves it open. The variables of a function are new ones in
    /// each call, so for those only the call that is looked at counts.
    /// </summary>
    private Earlier WriteAccess(Func<AccessChange, bool?> match, ISymbol? holder, IReadOnlyCollection<ISymbol> variables)
    {
      if (_at is null) return Earlier.No;
      var within = _at.Ancestors().Concat(_way.Values.SelectMany(use => use.Ancestors()))
        .FirstOrDefault(node => IsFunction(node) && _way.ContainsKey(node) && variables.Any(variable => IsLocalOf(node, variable)));
      var result = Earlier.No;
      foreach (var up in _accessChanges)
      {
        if (up.Down || match(up) is not { } certain) continue;
        var earlier = HappensBefore(up, holder, within);
        if (earlier == Earlier.Yes && (!certain || UnseenSets() || IsUndone(up, variables))) earlier = Earlier.Maybe;
        if (earlier > result) result = earlier;
      }
      return result;
    }

    /// <summary>
    /// Whether the object is downgraded, or a variable it was found by means
    /// another one or a list more than then, before the judged change.
    /// </summary>
    private bool IsUndone(AccessChange up, IReadOnlyCollection<ISymbol> variables)
      => _accessChanges.Any(down => down.Down && (down.Open || ReachOf(down).Overlaps(ReachOf(up)))
          && (IsBefore(up, down) || UnseenAround(down.Call) != UnseenAround(up.Call) || PlacesOf(down).Any(place => CallThatRuns(place.Node) is not null || RunsLater(place.Node))) && HappensBefore(down, null) != Earlier.No)
        || _root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => variables.SelectMany(SameLists).Any(variable => variable.Name == name.Identifier.ValueText)
          && IsSetAt(name) && _model.GetSymbolInfo(name).Symbol is { } symbol
          && (variables.Contains(symbol, SymbolEqualityComparer.Default) || SetHere(name) is null && variables.SelectMany(SameLists).Contains(symbol, SymbolEqualityComparer.Default))
          && PlacesOf(name) is var places
          && IsAfter(up, Compare(PlacesOf(up), places, null), name) && Compare(places, PlacesOnWay(_at!, _way), null) != Earlier.No);

    /// <summary>All variables the objects of an open mode change may be in, the ones handed over to its function included.</summary>
    private HashSet<ISymbol> ReachOf(AccessChange change)
    {
      if (_reach.TryGetValue(change, out var known)) return known;
      var reach = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
      var pending = new Queue<ISymbol>(change.Holders.Keys);
      while (pending.TryDequeue(out var symbol))
      {
        if (!reach.Add(symbol) || symbol is not IParameterSymbol parameter) continue;
        foreach (var value in ValuesOf(parameter))
        {
          foreach (var next in SymbolsOf(value.Expression)) pending.Enqueue(next);
        }
      }
      return _reach[change] = reach;
    }

    /// <summary>Whether one change of the open mode comes before another; inside one call the order in the function counts.</summary>
    private bool IsBefore(AccessChange up, AccessChange down)
      => IsAfter(up, Compare(PlacesOf(up), PlacesOf(down), null), down.Held)
        || down.Inner is { } second && PlacesOf(up).Any(place => place.Node == down.Call) && IsBefore(up, second)
        || up.Inner is { } first && PlacesOf(down).Any(place => place.Node == up.Call) && IsBefore(first, down)
        || up.Call == down.Call && up.Inner is { } one && down.Inner is { } other && IsBefore(one, other);

    /// <summary>
    /// Whether something comes after the upgrade by this order. What comes only
    /// in the next round of a loop is upgraded again there, but not when each
    /// round upgrades another item.
    /// </summary>
    private bool IsAfter(AccessChange up, Earlier order, ExpressionSyntax what)
      => order == Earlier.Yes || order == Earlier.Maybe && SymbolsOf(up.Held).Except(SymbolsOf(what), SymbolEqualityComparer.Default).Any(IsItem);

    /// <summary>Whether a variable is one item of a list in each round: of a foreach, or of a function passed to ForEach or LINQ.</summary>
    private bool IsItem(ISymbol? symbol) => symbol is IParameterSymbol parameter
      ? OwnFunctionOf(parameter) is null
      : symbol?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax().FirstAncestorOrSelf<StatementSyntax>() is CommonForEachStatementSyntax;

    private IReadOnlyCollection<ISymbol> VariablesOf(ExpressionSyntax expression)
      => expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Select(name => _model.GetSymbolInfo(name).Symbol)
        .OfType<ISymbol>().Where(symbol => IsVariable(symbol) || IsOwnMember(symbol)).ToList();

    /// <summary>A field or property of a class the script declares.</summary>
    private bool IsOwnMember(ISymbol symbol) => symbol is IFieldSymbol or IPropertySymbol && !IsVariable(symbol)
      && symbol.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == _root.SyntaxTree);

    /// <summary>Whether a member of a class is named without a variable for its object: "Line" or "this.Line" in its own class, "Row.Last".</summary>
    private bool StandsAlone(IdentifierNameSyntax name) => name.Parent switch
    {
      MemberAccessExpressionSyntax access when access.Name == name => access.Expression is ThisExpressionSyntax or BaseExpressionSyntax
        || _model.GetSymbolInfo(access.Expression).Symbol is ITypeSymbol,
      MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax => false,
      AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } set => set.Left != name,
      _ => true,
    };

    /// <summary>A list that is a part of another one: pair.Value of a dictionary of lists.</summary>
    private bool IsListPart(MemberAccessExpressionSyntax access)
      => access.Parent is not InvocationExpressionSyntax && _model.GetSymbolInfo(access).Symbol is IPropertySymbol && IsList(_model.GetTypeInfo(access).Type);

    /// <summary>Whether a variable, or an item of the list in it, gets another value here.</summary>
    private bool IsSetAt(IdentifierNameSyntax name)
    {
      ExpressionSyntax target = name.Parent is MemberAccessExpressionSyntax access && access.Name == name ? access : name;
      while (target.Parent is ElementAccessExpressionSyntax element && element.Expression == target
        || target.Parent is MemberAccessExpressionSyntax part && part.Expression == target && (TupleFieldOf(part) is not null || IsListPart(part)))
      {
        target = (ExpressionSyntax)target.Parent;
      }
      return target.Parent switch
      {
        AssignmentExpressionSyntax or ArgumentSyntax { Parent: TupleExpressionSyntax } => AssignedTo(target) is not null,
        PrefixUnaryExpressionSyntax step => IsStep(step.Kind()),
        PostfixUnaryExpressionSyntax step => IsStep(step.Kind()),
        ArgumentSyntax passed => !passed.RefKindKeyword.IsKind(SyntaxKind.None) && !passed.RefKindKeyword.IsKind(SyntaxKind.InKeyword) || WriterOf(target) is not null,
        MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } member => member.Expression == target
          && member.Name.Identifier.ValueText is var method && (Reorders.Contains(method) || PutsIn.Contains(method) || TakesOut.Contains(method)),
        _ => false,
      };
    }

    /// <summary>Whether the change is made on the very expression that was upgraded: rows[i].line.UpgradeOpen(), then rows[i].line.</summary>
    private bool IsHeldForWrite(ExpressionSyntax receiver)
      => OwnersIn(receiver).Any(part => part is not IdentifierNameSyntax
        // Another call can hand out another object: queue.Dequeue(), then queue.Dequeue().
        && part.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().All(call => OpenModeOf(call) is not null)
        && WriteAccess(change => !change.ById && change.Exact && IsSame(Unwrap(change.Held), part) ? true : null, null, VariablesOf(part)) == Earlier.Yes);

    /// <summary>What a receiver is a part of, from the inside out, up to the whole object: row.line.PVIs, then row.line.</summary>
    private IEnumerable<ExpressionSyntax> OwnersIn(ExpressionSyntax receiver)
    {
      for (ExpressionSyntax? part = receiver; part is not null;)
      {
        part = Unwrap(part);
        yield return part;
        if (IsDatabaseObject(_model.GetTypeInfo(part).Type)) yield break;
        part = part switch
        {
          ElementAccessExpressionSyntax element => element.Expression,
          ElementBindingExpressionSyntax binding => ConditionalReceiverOf(binding),
          InvocationExpressionSyntax call => NameOf(call.Expression) is { } name ? ReceiverOf(name) : null,
          _ => NameOf(part) is { } name ? ReceiverOf(name) : null,
        };
      }
    }

    /// <summary>Whether an id read twice is the same one: ids[i++], queue.Dequeue() or a function of the script can give another each time.</summary>
    private bool MeansTheSame(ExpressionSyntax id) => id.DescendantNodesAndSelf().All(node => node switch
    {
      AssignmentExpressionSyntax => false,
      PrefixUnaryExpressionSyntax step => !IsStep(step.Kind()),
      PostfixUnaryExpressionSyntax step => !IsStep(step.Kind()),
      InvocationExpressionSyntax call => _model.GetSymbolInfo(call).Symbol is IMethodSymbol { MethodKind: not MethodKind.DelegateInvoke } method
        && BodyOf(method) is null && !TakesOut.Contains(method.Name),
      _ => true,
    });

    /// <summary>The same text about the same variables.</summary>
    private bool IsSame(ExpressionSyntax one, ExpressionSyntax other)
      => SyntaxFactory.AreEquivalent(one, other)
        && one.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Zip(other.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
          .All(pair => SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(pair.First).Symbol, _model.GetSymbolInfo(pair.Second).Symbol));

    /// <summary>
    /// Whether another call may have made the object of this id writable: one
    /// that got it by an id from the same variable or list. The closest shared
    /// variable decides: in a loop over a list each round has an id of its own.
    /// Without one, the ids may still be read from the same place.
    /// </summary>
    private bool MayBeOpenedForWrite(ExpressionSyntax id)
    {
      if (_at is null) return false;
      var ids = new List<ISymbol>();
      CollectIds(id, ids, 0);
      return _accessChanges.Any(up => !up.Down && !AreOtherItems(up.Held, id)
        && (ids.FirstOrDefault(up.Holders.ContainsKey) is { } shared ? HappensBefore(up, shared) != Earlier.No
          : (up.ById ? new[] { up.Held } : up.OpenedBy.OfType<InvocationExpressionSyntax>().Select(IdOf).OfType<ExpressionSyntax>()).Any(held => AreFromSamePlace(held, id))
            && HappensBefore(up, null) != Earlier.No));
    }

    /// <summary>Whether two calls may open the same object: by ids from the same variable or list.</summary>
    private bool MayBeSame(InvocationExpressionSyntax one, InvocationExpressionSyntax other)
    {
      if (one == other) return true;
      if (IdOf(one) is not { } first || IdOf(other) is not { } second || AreOtherItems(first, second)) return false;
      var (ids, others) = (new List<ISymbol>(), new List<ISymbol>());
      CollectIds(first, ids, 0);
      CollectIds(second, others, 0);
      return ids.Intersect(others, SymbolEqualityComparer.Default).Any() || AreFromSamePlace(first, second);
    }

    /// <summary>Whether two ids can be the same item of a list the drawing hands out: line.GetProfileIds()[0], and [i] of the same.</summary>
    private bool AreFromSamePlace(ExpressionSyntax one, ExpressionSyntax other)
      => PlacesOfId(one).Any(first => PlacesOfId(other).Any(second => IsSame(first.List, second.List)
        && (first.Item is null || second.Item is null || first.Item == second.Item)));

    /// <summary>Where an id is read from, through variables and functions of the script, with the item when its number is written out.</summary>
    private IReadOnlyList<(ExpressionSyntax List, string? Item)> PlacesOfId(ExpressionSyntax id)
    {
      if (_idPlaces.TryGetValue(id, out var known)) return known;
      var places = new List<(ExpressionSyntax, string?)>();
      var seen = new HashSet<ExpressionSyntax>();
      Trace(id, null);
      return _idPlaces[id] = places;

      void Trace(ExpressionSyntax? from, string? item)
      {
        if (from is null || !seen.Add(from = Unwrap(from)) || seen.Count > MaxSteps) return;
        var symbol = _model.GetSymbolInfo(from).Symbol;
        switch (from)
        {
          case ConditionalExpressionSyntax choice:
            Trace(choice.WhenTrue, item);
            Trace(choice.WhenFalse, item);
            return;
          case AssignmentExpressionSyntax assignment:
            Trace(assignment.Right, item);
            return;
          case ElementAccessExpressionSyntax element:
            Trace(element.Expression, ItemOf(element));
            return;
          case InvocationExpressionSyntax when symbol is IMethodSymbol method && BodyOf(method) is { } body:
            foreach (var result in ResultsOf(body)) Trace(result, null);
            return;
          case InvocationExpressionSyntax call when symbol is IMethodSymbol { ContainingNamespace: { } space } && space.ToDisplayString() == "System.Linq" && NameOf(call.Expression) is { } name:
            Trace(ReceiverOf(name), null);
            return;
          case IdentifierNameSyntax when symbol is not null && IsVariable(symbol) && ValuesOf(symbol) is { Count: > 0 } values:
            foreach (var value in values) Trace(value.Expression, IsList(TypeOf(symbol)) ? item : null);
            return;
        }
        places.Add((from, item));
      }
    }

    private static bool AreOtherItems(ExpressionSyntax one, ExpressionSyntax other)
      => ItemOf(one) is { } first && ItemOf(other) is { } second && first != second;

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
        if (_model.GetSymbolInfo(name).Symbol is not { } symbol || into.Contains(symbol, SymbolEqualityComparer.Default)) continue;
        if (symbol is IMethodSymbol method && BodyOf(method) is { } body)
        {
          into.Add(method.OriginalDefinition);
          foreach (var result in ResultsOf(body)) CollectIds(result, into, depth + 1);
          continue;
        }
        if (!IsVariable(symbol) || !HoldsIds(TypeOf(symbol))) continue;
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
      => _at is not null && _accessChanges.Any(change => change.Down && (change.Open || change.OpenedBy.OfType<InvocationExpressionSyntax>().Any(call => MayBeSame(call, opened)))
        && HappensBefore(change, _model.GetSymbolInfo(Unwrap(change.Held)).Symbol) != Earlier.No);

    /// <summary>
    /// Whether a change of the open mode comes before the judged change on the
    /// way that is looked at. When both are in the same call of a function,
    /// the order inside the function counts.
    /// </summary>
    private Earlier HappensBefore(AccessChange change, ISymbol? holder, SyntaxNode? within = null)
    {
      // A method of a class has no place in the script when only the framework calls it.
      if (UnseenAround(change.Call) != UnseenAround(_at!)) return Earlier.Maybe;
      var earlier = Compare(PlacesOf(change), PlacesOnWay(_at!, _way, within), holder);
      if (earlier == Earlier.Yes || change.Inner is not { Within: { } function } inner
        || !_way.TryGetValue(function, out var use) || use != change.Call) return earlier;
      var inside = HappensBefore(inner, holder, within);
      // Run for each item of a list, it has done only some of them by then.
      if (inside == Earlier.Yes && (use is not InvocationExpressionSyntax ? !IsDeclaredIn(function, holder)
        : holder is not null && IsDoneInRounds(new Place(FunctionOf(use), use, true, SymbolsOf(change.Held)), use, use, holder))) inside = Earlier.Maybe;
      return inside > earlier ? inside : earlier;
    }

    /// <summary>
    /// Compares the places where two statements take effect, by their order in
    /// the text of each function where both do. One place before is enough.
    /// </summary>
    private Earlier Compare(IReadOnlyList<Place> firsts, IReadOnlyList<Place> seconds, ISymbol? holder)
    {
      var result = Earlier.No;
      foreach (var second in seconds)
      {
        foreach (var first in firsts)
        {
          if (first.Function != second.Function) continue;
          // After a "goto" the text does not tell the order.
          var order = HasJumps(first.Function) ? Earlier.Maybe : first.Node != second.Node ? InOrder(first, second.Node, holder) : InNextRound(first.Node, first.Node, first.Function, holder);
          if (order == Earlier.Yes && !first.Certain) order = Earlier.Maybe;
          if (order > result) result = order;
        }
      }
      return result;
    }

    private bool HasJumps(SyntaxNode function)
      => _jumps.TryGetValue(function, out var known) ? known
        : _jumps[function] = function.DescendantNodes(node => node == function || !IsFunction(node)).OfType<GotoStatementSyntax>().Any();

    /// <summary>Whether a variable is declared by this very function, not by one inside or around it.</summary>
    private static bool IsLocalOf(SyntaxNode function, ISymbol variable)
      => variable.DeclaringSyntaxReferences.Any(declared => declared.GetSyntax().Ancestors().FirstOrDefault(IsFunction) == function);

    private static bool IsDeclaredIn(SyntaxNode node, ISymbol? holder)
      => holder?.DeclaringSyntaxReferences.Any(declared => node.Span.Contains(declared.Span)) == true;

    private Earlier InOrder(Place place, SyntaxNode second, ISymbol? holder)
    {
      if (UnseenAround(place.Node) != UnseenAround(second)) return Earlier.Maybe;
      var order = InText(place, second, holder);
      return order == Earlier.No && MayRunAfter(second, place.Node) ? Earlier.Maybe : order;
    }

    /// <summary>
    /// Whether a function that is handed on where it stands may run after a
    /// statement: anywhere inside the call when a function of the script only
    /// calls it, and at any later time when it is kept or read by LINQ later.
    /// </summary>
    private bool MayRunAfter(SyntaxNode passed, SyntaxNode first)
      => CallThatRuns(passed) is var call && (call is null ? RunsLater(passed) : call.Span.Contains(first.Span));

    private bool RunsLater(SyntaxNode passed)
      => passed is ExpressionSyntax and not InvocationExpressionSyntax && CallThatRuns(passed) is null && !RunsAtOnce(passed)
        && _model.GetTypeInfo((ExpressionSyntax)passed).ConvertedType is INamedTypeSymbol { DelegateInvokeMethod: not null };

    /// <summary>The call of a function of the script that a function is handed to, when it only calls it.</summary>
    private InvocationExpressionSyntax? CallThatRuns(SyntaxNode passed)
      => passed.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } } argument && ParameterOf(argument) is { } parameter
        && parameter.Type is INamedTypeSymbol { DelegateInvokeMethod: not null }
        && _root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(name => name.Identifier.ValueText == parameter.Name
          && SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(name).Symbol, parameter)).All(name =>
            name.Parent is InvocationExpressionSyntax run && run.Expression == name && FunctionOf(name) == OwnFunctionOf(parameter))
          ? call
          : null;

    /// <summary>The parameter of a function of the script an argument is handed over for.</summary>
    private IParameterSymbol? ParameterOf(ArgumentSyntax argument)
    {
      if (argument.Parent is not ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list
        || _model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || BodyOf(method) is null) return null;
      var parameters = method.OriginalDefinition.Parameters;
      return argument.NameColon is { } named ? parameters.FirstOrDefault(item => item.Name == named.Name.Identifier.ValueText)
        : parameters.ElementAtOrDefault(list.Arguments.IndexOf(argument));
    }

    private Earlier InText(Place place, SyntaxNode second, ISymbol? holder)
    {
      var (function, first) = (place.Function, place.Node);
      // An argument is evaluated before the call it is passed to, and a value before it is set.
      if (WholeOf(second) is var whole && whole.Span.Contains(first.Span)) return IsSkippable(first, whole, holder, place.About) ? Earlier.Maybe : Earlier.Yes;
      if (first.Span.Contains(second.Span)) return InNextRound(first, second, function, holder);
      var common = first.AncestorsAndSelf().First(node => node.Span.Contains(second.Span));
      var exclusive = common switch
      {
        IfStatementSyntax { Else: { } other } choice => choice.Statement.Span.Contains(first.Span) && other.Span.Contains(second.Span)
          || choice.Statement.Span.Contains(second.Span) && other.Span.Contains(first.Span),
        ConditionalExpressionSyntax choice => !choice.Condition.Span.Contains(first.Span) && !choice.Condition.Span.Contains(second.Span),
        SwitchStatementSyntax choice => !choice.Expression.Span.Contains(first.Span) && !choice.Expression.Span.Contains(second.Span),
        _ => false,
      };
      if (!exclusive && first.SpanStart < second.SpanStart)
      {
        return IsSkippable(first, common, holder, place.About) || holder is not null && IsDoneInRounds(place, common, second, holder) ? Earlier.Maybe : Earlier.Yes;
      }

      return InNextRound(common, second, function, holder);
    }

    /// <summary>The call or assignment a judged name or target belongs to.</summary>
    private static SyntaxNode WholeOf(SyntaxNode at)
    {
      var target = at.Parent is MemberAccessExpressionSyntax access && access.Name == at ? access : at;
      return target.Parent switch
      {
        InvocationExpressionSyntax call when call.Expression == target => call,
        AssignmentExpressionSyntax set when set.Left == target => set,
        _ => at,
      };
    }

    /// <summary>
    /// Whether a statement that stands later still comes before in the next
    /// round of a loop, or in the next run of a function that is passed on,
    /// unless each round has a variable of its own.
    /// </summary>
    private static Earlier InNextRound(SyntaxNode common, SyntaxNode second, SyntaxNode function, ISymbol? holder)
    {
      for (var node = common; node is not null && node != function; node = node.Parent)
      {
        if ((IsLoop(node) || node == second && node is not InvocationExpressionSyntax) && !IsDeclaredIn(node, holder)) return Earlier.Maybe;
      }
      return Earlier.No;
    }

    /// <summary>
    /// Whether the first statement does one item of a list in each round and
    /// the second stands in the same round: an object that is not of this round
    /// may still have to wait for its turn.
    /// </summary>
    private bool IsDoneInRounds(Place place, SyntaxNode common, SyntaxNode second, ISymbol holder)
    {
      for (var node = common; node is not null && node != place.Function; node = node.Parent)
      {
        if (node is not CommonForEachStatementSyntax loop || IsDeclaredIn(loop, holder)) continue;
        if (VariablesOf(loop).Any(item => place.About.Contains(item, SymbolEqualityComparer.Default))) return true;
        // foreach (var x in items.Select(x => { x.UpgradeOpen(); return x; })): each one when its round comes.
        if (place.Node is not InvocationExpressionSyntax && loop.Expression.Span.Contains(place.Node.Span) && loop.Statement.Span.Contains(second.Span)) return true;
      }
      return place.Function is AnonymousFunctionExpressionSyntax lambda && StoredIn(lambda) is null && !IsDeclaredIn(lambda, holder)
        && UsesItemOf(lambda, place.About);
    }

    private IReadOnlyCollection<ISymbol> VariablesOf(CommonForEachStatementSyntax loop) => loop switch
    {
      ForEachStatementSyntax one => _model.GetDeclaredSymbol(one) is { } item ? new[] { item } : Array.Empty<ISymbol>(),
      ForEachVariableStatementSyntax parts => parts.Variable.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>()
        .Select(part => _model.GetDeclaredSymbol(part)).OfType<ISymbol>().ToList(),
      _ => Array.Empty<ISymbol>(),
    };

    /// <summary>
    /// Whether the text up to the common part may run without this statement:
    /// it is in a branch, in a loop that may have no round, or in a try whose
    /// failure is caught. A foreach over the objects themselves reaches each of
    /// them, unless a round is cut short. The object is writable all the same
    /// after "if (!x.IsWriteEnabled) x.UpgradeOpen()", and when the other branch
    /// opens it for write as well.
    /// </summary>
    private bool IsSkippable(SyntaxNode statement, SyntaxNode common, ISymbol? holder, IReadOnlyCollection<ISymbol> about)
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
          CommonForEachStatementSyntax loop => node == loop.Statement
            && !VariablesOf(loop).Any(item => about.Contains(item, SymbolEqualityComparer.Default)),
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
          || _accessChanges.Any(up => up.Call == statement && !up.ById && up.Exact && IsSame(Unwrap(up.Held), Unwrap(part)));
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

    /// <summary>
    /// The member of a class around a place that runs where its name does not
    /// stand, or stands for a value: an accessor, an operator, a constructor,
    /// Compare for a sort, Dispose at the end of "using". When it runs cannot be
    /// told; null for all other places.
    /// </summary>
    private SyntaxNode? UnseenAround(SyntaxNode place) => _unseen.Count == 0 ? null : place.AncestorsAndSelf().FirstOrDefault(_unseen.Contains);

    private bool IsUnseen(SyntaxNode node) => node switch
    {
      AccessorDeclarationSyntax accessor => accessor.Body is not null || accessor.ExpressionBody is not null,
      PropertyDeclarationSyntax property => property.ExpressionBody is not null,
      IndexerDeclarationSyntax indexer => indexer.ExpressionBody is not null,
      // A function of the script itself is a method here too, and only one with "this" can run without being named.
      MethodDeclarationSyntax method => RunsByItself.Contains(method.Identifier.ValueText)
          && (method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true
            || method.Parent is BaseTypeDeclarationSyntax && !method.Modifiers.Any(SyntaxKind.StaticKeyword))
        || method.Parent is BaseTypeDeclarationSyntax && (UsesOf(method).Count == 0 || _model.GetDeclaredSymbol(method) is { } own
          && (own.IsOverride || own.ContainingType.AllInterfaces.SelectMany(contract => contract.GetMembers())
            .Any(member => SymbolEqualityComparer.Default.Equals(own.ContainingType.FindImplementationForInterfaceMember(member), own)))),
      BaseMethodDeclarationSyntax => true,
      EqualsValueClauseSyntax value => value.Parent is PropertyDeclarationSyntax
        || value.Parent is VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax { Parent: BaseTypeDeclarationSyntax } },
      _ => false,
    };

    /// <summary>Whether such a member changes more than variables of its own; a constructor may set the fields of the new object.</summary>
    private bool UnseenSets() => _unseenSets ??= _unseen.Any(member => member.DescendantNodes().Any(node => node switch
    {
      AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } => false,
      AssignmentExpressionSyntax set => SetsOutside(member, set.Left),
      PrefixUnaryExpressionSyntax step when IsStep(step.Kind()) => SetsOutside(member, step.Operand),
      PostfixUnaryExpressionSyntax step when IsStep(step.Kind()) => SetsOutside(member, step.Operand),
      ArgumentSyntax passed => passed.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword && passed.Expression is not DeclarationExpressionSyntax
        && SetsOutside(member, passed.Expression) || WriterOf(passed.Expression) is not null,
      InvocationExpressionSyntax call => _model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || method.MethodKind == MethodKind.DelegateInvoke || BodyOf(method) is not null
        || NameOf(call.Expression) is { } name && ReceiverOf(name) is { } list && IsList(_model.GetTypeInfo(list).Type) && SetsOutside(member, list)
          && name.Identifier.ValueText is var verb && (PutsIn.Contains(verb) || TakesOut.Contains(verb) || Reorders.Contains(verb)),
      _ => false,
    }));

    private bool SetsOutside(SyntaxNode member, ExpressionSyntax target)
    {
      target = Unwrap(target);
      if (target is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } own) target = own.Name;
      if (target is DeclarationExpressionSyntax) return false;
      return target is not IdentifierNameSyntax || _model.GetSymbolInfo(target).Symbol is not { } symbol
        || !(symbol is ILocalSymbol or IParameterSymbol && IsDeclaredIn(member, symbol) || member is ConstructorDeclarationSyntax && !symbol.IsStatic && IsOwnMember(symbol));
    }

    private static bool IsFunction(SyntaxNode node)
      => node is LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AnonymousFunctionExpressionSyntax;

    /// <summary>Whether a branch surely upgrades what the variable holds, or sets it to an object opened for write.</summary>
    private bool OpensForWrite(SyntaxNode? branch, ISymbol? holder)
      => branch is not null && holder is not null
        && (_accessChanges.Any(up => !up.Down && !up.ById && branch.Span.Contains(up.Call.Span) && up.Holders.GetValueOrDefault(holder)
            && up.Certain && !IsSkippable(up.Call, branch, holder, SymbolsOf(up.Held)))
          || branch.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(set =>
            SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(set.Left).Symbol, holder)
            && Unwrap(set.Right) is InvocationExpressionSyntax opened && OpenModeOf(opened) == Origin.Write
            && !IsSkippable(set, branch, holder, SymbolsOf(set.Right))));

    /// <summary>
    /// The places where a statement takes effect, innermost first: where it
    /// stands, then every use of the function it is in, and so on outwards. One
    /// that its function may pass over is not certain further out.
    /// </summary>
    private IReadOnlyList<Place> PlacesOf(SyntaxNode node)
      => _places.TryGetValue(node, out var known) ? known : _places[node] = PlacesOf(node, Array.Empty<ISymbol>(), true, null);

    /// <summary>The same for a change of the open mode; about a parameter it says nothing outside the function.</summary>
    private IReadOnlyList<Place> PlacesOf(AccessChange change)
      => _places.TryGetValue(change, out var known) ? known : _places[change] = PlacesOf(change.Call, SymbolsOf(change.Held), change.Certain, change.Within);

    private IReadOnlyList<Place> PlacesOf(SyntaxNode node, IReadOnlyCollection<ISymbol> about, bool sure, SyntaxNode? within)
    {
      var places = new List<Place>();
      var pending = new Queue<Place>();
      var seen = new HashSet<SyntaxNode>();
      pending.Enqueue(new Place(FunctionOf(node), node, sure, about));
      while (pending.TryDequeue(out var next))
      {
        if (!seen.Add(next.Node) || seen.Count > MaxSteps) continue;
        places.Add(next);
        var function = next.Function;
        if (function == _root || function == within) continue;
        // A function with "yield" runs only while its result is read.
        var certain = next.Certain && !IsSkippable(next.Node, function, null, next.About) && !IsCutShort(function, next.Node)
          && !HasJumps(function)
          && !function.DescendantNodes(inner => inner == function || !IsFunction(inner)).OfType<YieldStatementSyntax>().Any();
        foreach (var use in UsesOf(function))
        {
          // For no item a passed function never runs: only what is done to the items themselves is certain.
          var given = use is InvocationExpressionSyntax || !UsesItemOf(function, next.About) ? null
            : next.About.OfType<IParameterSymbol>().Where(parameter => FunctionOfParameter(parameter) == function).Select(parameter => ItemsFor(use, parameter)).FirstOrDefault(items => items is not null);
          pending.Enqueue(new Place(FunctionOf(use), use, certain && (use is InvocationExpressionSyntax || given is not null && RunsAtOnce(use)),
            given is null ? Array.Empty<ISymbol>() : SymbolsOf(given)));
        }
      }
      return places;
    }

    /// <summary>The places of a statement on one way to it, or only those inside one function on the way.</summary>
    private IReadOnlyList<Place> PlacesOnWay(SyntaxNode node, Dictionary<SyntaxNode, SyntaxNode> way, SyntaxNode? within = null)
    {
      var places = new List<Place>();
      while (true)
      {
        var function = FunctionOf(node);
        places.Add(new Place(function, node, true, Array.Empty<ISymbol>()));
        if (function == within || !way.TryGetValue(function, out var use)) return places;
        node = use;
      }
    }

    private bool UsesItemOf(SyntaxNode function, IReadOnlyCollection<ISymbol> about)
      => about.OfType<IParameterSymbol>().Any(parameter => parameter.DeclaringSyntaxReferences.Any(declared =>
        declared.GetSyntax().Ancestors().FirstOrDefault(IsFunction) == function));

    /// <summary>
    /// Whether a function that is passed on has run when that statement is done:
    /// passed to a list's own ForEach, or to LINQ that is read to its end there. A LINQ
    /// sequence that is only built has run nothing yet, and First stops early.
    /// </summary>
    private bool RunsAtOnce(SyntaxNode passed)
    {
      if (passed.Parent is not ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }) return false;
      if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method) return false;
      if (method.Name == "ForEach" && (IsList(method.ContainingType) || IsType(method.ContainingType, "System", "Array"))) return true;
      while (method.ContainingNamespace?.ToDisplayString() == "System.Linq")
      {
        if (ReadsAll.Contains(method.Name)) return true;
        if (!PassesOn.Contains(method.Name)) return false;
        if (call.Parent is CommonForEachStatementSyntax loop && loop.Expression == call) return !IsCutShort(loop, loop.Statement);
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
      _several.Clear();
      _steps = 0;
      _partsFollowed.Clear();
      _anyCall = false;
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
        case var list when list.GetType().Name == "CollectionExpressionSyntax":
          foreach (var item in list.ChildNodes()) Next(item.ChildNodes().OfType<ExpressionSyntax>().FirstOrDefault());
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
        var values = HandedOver(symbol) ?? ValuesOf(symbol);
        if (WriteAccess(symbol) != Earlier.No)
        {
          // "all.Add(a)" in a loop, then a.UpgradeOpen(): that is the last one only.
          if (depth > 0 && _accessChanges.Any(up => !up.Down && up.Holders.ContainsKey(symbol) && IsReplacedBetween(symbol, expression, up.Call))) _several.Add(expression);
          sources.Add(expression);
          return;
        }
        if (!path.Add(symbol)) return;
        if (values.Count == 0) sources.Add(expression);
        foreach (var value in values)
        {
          if (value.Part == Elsewhere) sources.Add(expression);
          else if (!_anyCall && FunctionOf(value.Expression) is var setter && _way.ContainsKey(setter) && !IsDeclaredIn(setter, symbol))
          {
            // "last = x" in a function that is on the way: another call of it may have set it.
            _anyCall = true;
            if (value.Part is not { } item) Follow(value.Expression, sources, new HashSet<ISymbol>(SymbolEqualityComparer.Default) { symbol }, depth + 1);
            else FollowPart(value.Expression, null, item, Next, path, depth);
            _anyCall = false;
          }
          else if (value.Part is not { } part) Next(value.Expression);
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

    /// <summary>What a parameter is at the use of its function that is on the way looked at; null when it is none of these.</summary>
    private IReadOnlyList<(ExpressionSyntax Expression, int? Part)>? HandedOver(ISymbol symbol)
      => !_anyCall && symbol is IParameterSymbol parameter && OwnFunctionOf(parameter) is { } function && _way.TryGetValue(function, out var use)
        ? ArgumentsAt(use, parameter).Select(argument => (argument, (int?)null)).Concat(SetTo(parameter)).ToList()
        : null;

    private void FollowCall(InvocationExpressionSyntax call, Action<ExpressionSyntax?> next, HashSet<ISymbol> path)
    {
      if (_model.GetSymbolInfo(call).Symbol is not IMethodSymbol method || OpenModeOf(call) is not null)
      {
        next(null);
        return;
      }

      if (method.ContainingNamespace?.ToDisplayString() == "System.Linq")
      {
        FollowLinq(call, method, next);
        return;
      }

      // The script's own function: what it returns.
      if (BodyOf(method) is { } body)
      {
        if (!path.Add(method.OriginalDefinition)) return;
        foreach (var result in ResultsOf(body)) next(result);
        path.Remove(method.OriginalDefinition);
        return;
      }

      next(!method.IsStatic && (IsCivil(method.ContainingType) || IsList(method.ContainingType)) && !IsWholeObjectOf(method)
        && NameOf(call.Expression) is { } name ? ReceiverOf(name) : null);
    }

    /// <summary>
    /// What a LINQ call hands on: the items of every list it is given that are
    /// of a type in its result (both of a.Concat(b), but not b of a.Except(b)),
    /// the single ones (Append, FirstOrDefault), and what its functions return.
    /// </summary>
    private void FollowLinq(InvocationExpressionSyntax call, IMethodSymbol method, Action<ExpressionSyntax?> next)
    {
      var whole = (method.ReducedFrom ?? method).OriginalDefinition;
      var isReduced = method.MethodKind == MethodKind.ReducedExtension;
      var isAny = false;
      foreach (var parameter in whole.Parameters)
      {
        if (whole.Name is "Except" or "ExceptBy" or "IntersectBy" && parameter.Ordinal == 1) continue;
        var isFunction = (parameter.Type as INamedTypeSymbol)?.DelegateInvokeMethod;
        var made = isFunction is null ? parameter.Type : isFunction.ReturnType;
        // The key of a group or a dictionary is no item of it.
        if (!whole.TypeParameters.Any(item => item.Name != "TKey" && Mentions(whole.ReturnType, item) && (SymbolEqualityComparer.Default.Equals(made, item) || IsListOf(made, item)))) continue;
        if (ArgumentFor(call, parameter, isReduced) is not { } given)
        {
          if (!parameter.IsOptional) next(null);
        }
        else if (isFunction is null) next(given);
        else if (given is LambdaExpressionSyntax lambda) foreach (var result in ResultsOf(lambda.Body)) next(result);
        else next(null);
        isAny = true;
      }
      // Cast and OfType say nothing about where the items come from.
      if (!isAny) next(ArgumentFor(call, whole.Parameters[0], isReduced));
    }

    private static bool Mentions(ITypeSymbol type, ITypeSymbol item) => SymbolEqualityComparer.Default.Equals(type, item) || type switch
    {
      IArrayTypeSymbol array => Mentions(array.ElementType, item),
      INamedTypeSymbol named => named.TypeArguments.Any(own => Mentions(own, item)),
      _ => false,
    };

    /// <summary>The text of a function of the script; null for any other.</summary>
    private SyntaxNode? BodyOf(IMethodSymbol method)
      => (method.ReducedFrom ?? method).DeclaringSyntaxReferences.FirstOrDefault(reference => reference.SyntaxTree == _root.SyntaxTree)?.GetSyntax() switch
      {
        LocalFunctionStatementSyntax local => (SyntaxNode?)local.Body ?? local.ExpressionBody?.Expression,
        MethodDeclarationSyntax own => (SyntaxNode?)own.Body ?? own.ExpressionBody?.Expression,
        _ => null,
      };

    /// <summary>A Civil member that hands out another whole object; a list's own items are what was put in.</summary>
    private static bool IsWholeObjectOf(IMethodSymbol method) => IsCivil(method.ContainingType) && IsDatabaseObject(method.ReturnType);

    /// <summary>The part of a tuple a member access means; null for a member of anything else.</summary>
    private IFieldSymbol? TupleFieldOf(MemberAccessExpressionSyntax access)
      => _model.GetSymbolInfo(access).Symbol is IFieldSymbol { ContainingType.IsTupleType: true } field ? field : null;

    private static string? NameOfPart(IFieldSymbol field) => field.ContainingType.IsTupleType ? (field.CorrespondingTupleField ?? field).Name : null;

    /// <summary>
    /// Whether a value may get from one expression to the other. It cannot when
    /// no chain of statements, each naming some of the same things, connects them.
    /// </summary>
    private bool MayShare(ExpressionSyntax one, ExpressionSyntax other)
    {
      var first = GroupsOf(one);
      var second = GroupsOf(other);
      return first.Count == 0 || second.Count == 0 || first.Any(group => group is null || second.Any(found => found is null || found == group));
    }

    private IReadOnlyList<HashSet<ISymbol>?> GroupsOf(ExpressionSyntax expression)
    {
      if (_groups.TryGetValue(expression, out var known)) return known;
      _together ??= CollectTogether();
      return _groups[expression] = NamedIn(expression.DescendantNodesAndSelf()).Select(symbol => _together.GetValueOrDefault(symbol)).Distinct().ToList();
    }

    /// <summary>For each name the script declares, all names that statements connect it with.</summary>
    private Dictionary<ISymbol, HashSet<ISymbol>> CollectTogether()
    {
      var together = new Dictionary<ISymbol, HashSet<ISymbol>>(SymbolEqualityComparer.Default);
      foreach (var unit in _root.DescendantNodes())
      {
        if (unit is BlockSyntax or GlobalStatementSyntax || unit is not (StatementSyntax or MemberDeclarationSyntax)) continue;
        // A type counts as a whole; else what stands in a statement inside this one is that one's, but a lambda is part of it.
        var names = NamedIn(unit.DescendantNodesAndSelf(node => node == unit || unit is BaseTypeDeclarationSyntax || node is not StatementSyntax
          || node.Ancestors().TakeWhile(outer => outer != unit).Any(outer => outer is AnonymousFunctionExpressionSyntax)));
        // What a function returns gets to where its name stands.
        if (unit is ReturnStatementSyntax or YieldStatementSyntax
          && unit.Ancestors().FirstOrDefault(node => node is LocalFunctionStatementSyntax or MethodDeclarationSyntax) is { } function
          && _model.GetDeclaredSymbol(function) is { } returning) names.Add(returning);
        var group = names.SelectMany(name => together.TryGetValue(name, out var known) ? known : new HashSet<ISymbol>(SymbolEqualityComparer.Default) { name })
          .ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var name in group) together[name] = group;
      }
      return together;
    }

    /// <summary>What the script itself declares and names in these places.</summary>
    private HashSet<ISymbol> NamedIn(IEnumerable<SyntaxNode> nodes)
    {
      var names = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
      foreach (var node in nodes)
      {
        var symbol = node is SimpleNameSyntax ? _model.GetSymbolInfo(node).Symbol
          : node is VariableDeclaratorSyntax or SingleVariableDesignationSyntax or ParameterSyntax or ForEachStatementSyntax
            or LocalFunctionStatementSyntax or MemberDeclarationSyntax ? _model.GetDeclaredSymbol(node) : null;
        symbol = symbol is IMethodSymbol method ? (method.ReducedFrom ?? method).OriginalDefinition : symbol?.OriginalDefinition;
        if (symbol is null or IFieldSymbol { ContainingType.IsTupleType: true }) continue;
        if (symbol.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == _root.SyntaxTree)) names.Add(symbol);
      }
      return names;
    }

    /// <summary>Each "t.Item1 = value" of the script; no value where it cannot be told.</summary>
    private IReadOnlyList<(ExpressionSyntax Tuple, string Part, ExpressionSyntax? Value)> PartsSet()
      => _partsSet ??= _root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
        .Select(access => (Access: access, Set: AssignedTo(access), Part: TupleFieldOf(access) is { } field ? NameOfPart(field) : null))
        .Where(found => found.Set is not null && found.Part is not null)
        .Select(found => (found.Access.Expression, found.Part!, found.Set!.Value.Part is null ? found.Set.Value.Expression : null)).ToList();

    /// <summary>The variable that "t", "t.Item1" and "rows[0].Item1" start with.</summary>
    private ISymbol? RootOf(ExpressionSyntax expression)
    {
      while (Unwrap(expression) is var inner && inner is ElementAccessExpressionSyntax or MemberAccessExpressionSyntax)
      {
        if (inner is MemberAccessExpressionSyntax access && _model.GetSymbolInfo(access).Symbol is { } own && IsVariable(own) && TupleFieldOf(access) is null) return own;
        expression = inner is ElementAccessExpressionSyntax item ? item.Expression : ((MemberAccessExpressionSyntax)inner).Expression;
      }
      return _model.GetSymbolInfo(Unwrap(expression)).Symbol;
    }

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
      // "t.Item1 = other": found by the part, in any tuple that may have to do with this one.
      if (member is IFieldSymbol field && NameOfPart(field) is { } own)
      {
        foreach (var set in PartsSet())
        {
          // "a.Item1 = b.Item1; b.Item1 = a.Item1": each is followed once.
          if (set.Part != own || !MayShare(set.Tuple, container) || !_partsFollowed.Add(set.Tuple)) continue;
          next(set.Value);
          _partsFollowed.Remove(set.Tuple);
        }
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
          case SingleVariableDesignationSyntax { Parent: DeclarationExpressionSyntax { Parent: ArgumentSyntax { Parent: ArgumentListSyntax } passed } }:
            values.AddRange(HandedBack(passed));
            break;
          case SingleVariableDesignationSyntax designation when DesignatedBy(designation) is { } matched:
            values.Add(matched);
            break;
          case ParameterSyntax when symbol is IParameterSymbol parameter:
            // items.Where(item => ...), items.ForEach(item => ...): one item of the list.
            var given = OwnFunctionOf(parameter) is { } function ? UsesOf(function).SelectMany(use => ArgumentsAt(use, parameter))
              : declaration.Ancestors().FirstOrDefault(IsFunction) is { } lambda && ItemsFor(lambda, parameter) is { } items ? new[] { items }
              : Enumerable.Empty<ExpressionSyntax>();
            values.AddRange(given.Select(argument => (argument, (int?)null)));
            break;
        }
      }

      foreach (var use in _root.DescendantNodes().OfType<IdentifierNameSyntax>())
      {
        if (use.Identifier.ValueText != symbol.Name && !SameLists(symbol).Any(same => same.Name == use.Identifier.ValueText)) continue;
        if (use.Parent is ArgumentSyntax passed && SetHere(use) is { Part: Elsewhere })
        {
          if (SymbolEqualityComparer.Default.Equals(_model.GetSymbolInfo(use).Symbol, symbol)) values.AddRange(HandedBack(passed));
          continue;
        }
        if (_model.GetSymbolInfo(use).Symbol is not { } found) continue;
        if (SetHere(use) is { } set)
        {
          if (SymbolEqualityComparer.Default.Equals(found, symbol)) values.Add(set);
          continue;
        }
        if (!IsList(TypeOf(symbol)) || !SameLists(symbol).Contains(found, SymbolEqualityComparer.Default)) continue;
        // list[i] = x, list.Add(x), and groups[key].Add(x) for a list in the list.
        foreach (var target in StandingFor(use, new HashSet<SyntaxNode>()))
        {
          if (target != use && AssignedTo(target) is { } put) values.Add(put);
          else if (target.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access && access.Expression == target
            && PutsIn.Contains(access.Name.Identifier.ValueText) && call.ArgumentList.Arguments is { Count: > 0 } items)
          {
            // A priority queue takes the item first.
            values.Add(((access.Name.Identifier.ValueText == "Enqueue" ? items[0] : items.Last()).Expression, null));
          }
          else if (WriterOf(target) is { } writer) values.Add((writer, Elsewhere));
        }
      }
      return _values[symbol] = values;
    }

    /// <summary>
    /// The whole expressions that may stand for a list, or for a list in it,
    /// where its name stands: "groups[key]", "pair.Value", "(c ? a : b)",
    /// "groups.Values.First()", and each call of a function that returns it.
    /// </summary>
    private IEnumerable<ExpressionSyntax> StandingFor(ExpressionSyntax list, HashSet<SyntaxNode> passed)
    {
      while (passed.Add(list) && list.Parent is { } parent)
      {
        if (parent is ReturnStatementSyntax or ArrowExpressionClauseSyntax or LambdaExpressionSyntax)
        {
          var function = FunctionOf(list);
          return function == _root ? Array.Empty<ExpressionSyntax>()
            : UsesOf(function).OfType<InvocationExpressionSyntax>().SelectMany(call => StandingFor(call, passed)).ToList();
        }
        var whole = parent switch
        {
          ElementAccessExpressionSyntax item when item.Expression == list => item,
          MemberAccessExpressionSyntax part when part.Expression == list && IsListPart(part) => part,
          MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } access when access.Expression == list && HandsListOn(access, call) => call,
          ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax or CastExpressionSyntax => (ExpressionSyntax)parent,
          ConditionalExpressionSyntax choice when choice.Condition != list => choice,
          BinaryExpressionSyntax either when either.IsKind(SyntaxKind.CoalesceExpression) => either,
          _ => null,
        };
        if (whole is null) break;
        list = whole;
      }
      return new[] { list };
    }

    /// <summary>Whether a call on a list of lists gives one of them, or some of them: groups.Values.First().</summary>
    private bool HandsListOn(MemberAccessExpressionSyntax access, InvocationExpressionSyntax call)
      => HoldsLists(_model.GetTypeInfo(access.Expression).Type) && IsList(_model.GetTypeInfo(call).Type);

    /// <summary>Whether the items of a list are lists, or pairs with a list.</summary>
    private static bool HoldsLists(ITypeSymbol? type) => type switch
    {
      IArrayTypeSymbol array => IsList(array.ElementType) || HoldsLists(array.ElementType),
      // The values of a dictionary are a type inside it.
      INamedTypeSymbol named => named.TypeArguments.Any(item => IsList(item) || HoldsLists(item)) || HoldsLists(named.ContainingType),
      _ => false,
    };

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
      return TestedBy(node) is { } tested ? (tested, null) : null;
    }

    /// <summary>What a whole pattern is asked of: "a" in "a is { Name: ... }"; null for a pattern inside another one.</summary>
    private static ExpressionSyntax? TestedBy(SyntaxNode pattern)
    {
      while (pattern.Parent is UnaryPatternSyntax or ParenthesizedPatternSyntax or BinaryPatternSyntax) pattern = pattern.Parent;
      return pattern.Parent switch
      {
        IsPatternExpressionSyntax test => test.Expression,
        CasePatternSwitchLabelSyntax label => label.FirstAncestorOrSelf<SwitchStatementSyntax>()?.Expression,
        SwitchExpressionArmSyntax arm => (arm.Parent as SwitchExpressionSyntax)?.GoverningExpression,
        _ => null,
      };
    }

    /// <summary>
    /// For a property named in a pattern ("a is { Part: { Name: ... } }"), the
    /// object the outermost pattern is asked of; its parts were opened as it was.
    /// </summary>
    private static ExpressionSyntax? AskedInPattern(SimpleNameSyntax name)
    {
      if (name.FirstAncestorOrSelf<SubpatternSyntax>() is not { ExpressionColon: { } asked } inner || !asked.Span.Contains(name.Span)) return null;
      SyntaxNode? pattern = inner.Parent?.Parent;
      while (pattern?.Parent is UnaryPatternSyntax or ParenthesizedPatternSyntax or BinaryPatternSyntax or SubpatternSyntax)
        pattern = pattern.Parent is SubpatternSyntax outer ? outer.Parent?.Parent : pattern.Parent;
      return pattern is null ? null : TestedBy(pattern);
    }

    /// <summary>What a lambda or a function body evaluates to, item by item with "yield"; returns of nested functions are not its own.</summary>
    private static IEnumerable<ExpressionSyntax> ResultsOf(SyntaxNode body) => body is ExpressionSyntax expression
      ? new[] { expression }
      : body.DescendantNodes(node => node == body || node is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
        .Select(statement => statement is ReturnStatementSyntax result ? result.Expression : (statement as YieldStatementSyntax)?.Expression)
        .OfType<ExpressionSyntax>();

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
      => ChangingWords.Contains(FirstWord(name)) || ChangingNames.Contains(name);

    /// <summary>"Add" of AddPVI; empty for a name that does not start with a capital letter.</summary>
    private static string FirstWord(string name)
    {
      if (name.Length == 0 || !char.IsAsciiLetterUpper(name[0])) return string.Empty;
      var end = 1;
      while (end < name.Length && !char.IsUpper(name[end])) end++;
      return name[..end];
    }

    private static Finding Found(Rule rule, ISymbol member, SyntaxNode at)
      => new(rule, ScriptSandbox.DisplayName(member), at.GetLocation().GetLineSpan().StartLinePosition.Line + 1);
  }
}
