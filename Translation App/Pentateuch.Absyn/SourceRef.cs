namespace Pentateuch.Absyn;

/// <summary>
/// Where something came from in the source repository. 
/// Carried by behaviour constructs and by diagnostics, 
/// so anything the tool reports can be traced back to the code it was derived from.
/// </summary>
public class SourceRef
{
    /// <summary>Path relative to the repository root.</summary>
    public string? File { get; set; }

    public int? Line { get; set; }

    /// <summary>
    /// Documentation comment id of the symbol, for example
    /// M:Shop.Cart.Total(System.Int32). Stable across edits that move code around,
    /// which a file and line are not.
    /// </summary>
    public string? Symbol { get; set; }

    public override string ToString()
    {
        var where = File ?? Symbol ?? "";
        return Line is null ? where : $"{where}:{Line}";
    }
}
