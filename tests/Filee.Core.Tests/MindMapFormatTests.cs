// Mind map formats (XMind .xmind, FreeMind / Freeplane .mm; issues #1004, #1543): extension lookup, read-only text
// category, Specialist grade, the Technical writing field, and existing text donuts learning the extensions without taking a user's own claim.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class MindMapFormatTests
{
    [Theory]
    [InlineData("plan.xmind", "xmind")]
    [InlineData("PLAN.XMIND", "xmind")]
    [InlineData("trip.mm", "mm")]
    [InlineData("Trip.MM", "mm")]
    public void Mind_map_files_are_recognised_by_their_extension(string file, string expectedId) =>
        Assert.Equal(expectedId, FormatRegistry.Detect(file)?.Id);

    [Theory]
    [InlineData("xmind", "XMind")]
    [InlineData("mm", "FreeMind")]
    public void Mind_maps_are_read_only_specialist_text_formats_in_writing(string id, string displayName)
    {
        var format = FormatRegistry.Get(id);

        Assert.Equal(displayName, format.DisplayName);
        Assert.Equal(FormatCategory.Text, format.Category);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["writing"], FormatFields.Of(format).Select(f => f.Id));
    }

    [Theory]
    [InlineData("plan.xmind")]
    [InlineData("trip.mm")]
    public void A_mind_map_uses_the_text_donut(string file) =>
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), [file])?.Id);

    [Fact]
    public void Version_104_text_donuts_learn_the_mind_maps_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("xmind");
        text.Remove("mm");

        Assert.True(SettingsMigrations.ApplyToLibrary(104, presets, profiles));
        Assert.Contains("xmind", text);
        Assert.Contains("mm", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(104, presets, profiles));

        text.Remove("xmind");
        profiles.Insert(0, new ToolbarProfile { Id = "my-maps", Name = "Maps", Extensions = ["XMIND"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(104, presets, profiles));
        Assert.DoesNotContain("xmind", text); // the user's own donut has it
        Assert.Equal("my-maps", ProfileSelector.Select(profiles, ["plan.xmind"])?.Id);
    }
}
