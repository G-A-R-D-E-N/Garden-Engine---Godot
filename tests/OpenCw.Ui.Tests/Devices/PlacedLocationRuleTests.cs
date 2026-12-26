using OpenCommonwealth.Services;
using Xunit;

namespace OpenCw.Ui.Tests
{
    public class PlacedLocationRuleTests
    {
        private static bool Wanted(string location) => location == "LocHome";

        [Theory]
        [InlineData(true, null, true)]
        [InlineData(false, null, false)]
        [InlineData(true, "", true)]
        [InlineData(false, "", false)]
        [InlineData(false, "LocHome", true)]
        [InlineData(true, "LocOther", false)]
        [InlineData(true, "LocHome", true)]
        public void A_direct_location_wins_and_the_cell_location_is_the_fallback(bool inCellLocation, string? direct, bool expected)
        {
            Assert.Equal(expected, PlacedLocationRule.InLocation(inCellLocation, direct, Wanted));
        }
    }
}
