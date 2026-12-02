using System.Text.RegularExpressions;
using MediClinicTrack.Models;

namespace MediClinicTrack.Tests;

// The staff name rule runs on the server AND in the browser (jQuery validation).
// Bug found in review: "\p{L}" worked on the server but the browser read it as the letter "p",
// so names like "Mpho" were refused before the form was sent.
public class NamePatternTests
{
    [Theory]
    [InlineData("Mpho")]
    [InlineData("Modisane")]
    [InlineData("Kagiso")]
    [InlineData("O'Brien")]
    [InlineData("Smith-Jones")]
    [InlineData("van der Berg")]
    [InlineData("Émile")]
    [InlineData("Zoë")]
    public void RealNames_AreAccepted(string name)
    {
        Assert.Matches(CreateStaffViewModel.NamePattern, name);
    }

    [Theory]
    [InlineData("Smith2")]
    [InlineData("-Smith")]
    [InlineData(" Smith")]
    [InlineData("Smith!")]
    [InlineData("a×b")]
    public void NonNames_AreRefused(string name)
    {
        Assert.DoesNotMatch(CreateStaffViewModel.NamePattern, name);
    }

    [Fact]
    public void Pattern_UsesOnlyFeaturesTheBrowserUnderstands()
    {
        // \p{...} (Unicode categories) needs the "u" flag in JavaScript, which jQuery
        // validation does not set. Keep it out of any [RegularExpression] pattern.
        Assert.DoesNotMatch(@"\\p\{", CreateStaffViewModel.NamePattern);
    }
}
