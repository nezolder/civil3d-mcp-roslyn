namespace Autodesk.Civil.DatabaseServices.Styles;

public enum SubassemblySubentityStyleType { MarkerType, LinkType, ShapeType }
public enum CodeSetStyleItemType { NormalItemType, DefaultItemType, NoCodeItemType }

public class StyleBase : RecipeFixtures.DbObject { }

public sealed class CodeSetStyle : StyleBase, IEnumerable<CodeSetStyleItem>
{
  // Read only in the fixture too. Selecting another type on a source style
  // would turn template discovery into a write.
  public SubassemblySubentityStyleType SubentityStyleType => SubassemblySubentityStyleType.LinkType;
  public List<CodeSetStyleItem> Items { get; } = new();
  public IEnumerator<CodeSetStyleItem> GetEnumerator() => Items.GetEnumerator();
  System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

public sealed record CodeSetStyleItem(SubassemblySubentityStyleType StyleType,
  CodeSetStyleItemType ItemType, string Code, string Description = "", string CodeStyleName = "");
