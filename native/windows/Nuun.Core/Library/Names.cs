using System.Globalization;

namespace Nuun.Core.Library;

/// <summary>Names as a person orders them, whatever their case, and «clip 2» before «clip 10» (`localizedStandardCompare` on Mac).</summary>
public static class Names
{
    public static int Compare(string a, string b) =>
        CultureInfo.CurrentCulture.CompareInfo.Compare(a, b, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);

    public static readonly IComparer<string> Comparer = Comparer<string>.Create(Compare);
}
