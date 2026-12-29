namespace Civil3DMcpPlugin;

/// <summary>
/// What DBMOD says about unsaved work. It is a sum of bits: 1 objects, 2 symbol
/// tables, 4 variables kept in the drawing, 8 window, 16 view, 32 fields. A zoom,
/// a pan or another window layout sets only 8 and 16: the drawing then holds
/// nothing that its file lacks, except how it was looked at. Every other bit,
/// also one that is not known here, counts as unsaved content.
/// </summary>
internal static class UnsavedContent
{
  private const int WindowAndView = 8 | 16;

  /// <summary>True as well when DBMOD could not be read (null): in doubt there is something to lose.</summary>
  internal static bool Has(int? dbmod) => dbmod is not int value || (value & ~WindowAndView) != 0;
}
