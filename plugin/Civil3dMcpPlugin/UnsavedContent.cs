namespace Civil3DMcpPlugin;

/// <summary>
/// What DBMOD says about unsaved work. It is a sum of bits: 1 objects, 2 symbol
/// tables, 4 variables kept in the drawing, 8 window, 16 view, 32 fields. A zoom
/// or a pan on the Model tab sets 16 alone: the drawing then holds nothing that
/// its file lacks, except how it was looked at. On a sheet the same 16 can mean
/// that a viewport got another scale or place (seen live: a zoom inside an
/// unlocked viewport), which is content. Everything else counts as well, also a
/// window change (8): a change of the tab sets it, and what was done on the
/// sheet before may be behind it.
/// </summary>
internal static class UnsavedContent
{
  private const int View = 16;

  /// <summary>True as well when DBMOD could not be read (null): in doubt there is something to lose.</summary>
  internal static bool Has(int? dbmod, bool onModelTab) => dbmod != 0 && !(dbmod == View && onModelTab);
}
