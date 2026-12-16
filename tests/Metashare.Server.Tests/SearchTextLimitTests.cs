using Metashare.Server.Features.Search;

namespace Metashare.Server.Tests;

/// <summary>
/// Search text (catalog lists, header suggestions, and the linked-record search) fits its limit in characters as members
/// see them, not in UTF-16 units (decision record 0003).
/// </summary>
public sealed class SearchTextLimitTests
{
    [Theory]
    [InlineData("e\u0301")]
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466")]
    [InlineData("a")]
    public void Search_text_of_200_characters_fits_and_201_do_not(string unit)
    {
        var fits = string.Concat(Enumerable.Repeat(unit, CatalogFilter.MaxTextLength));
        Assert.True(CatalogFilter.FitsTextLimit(fits));
        Assert.False(CatalogFilter.FitsTextLimit(fits + unit));
    }
}
