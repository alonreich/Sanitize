using System;
using System.Collections.Generic;
using RepoBuild;
using Xunit;

namespace Sanitization.Tests;

public sealed class CalVerTests
{
    private static readonly DateTime Day = new(2026, 12, 20, 14, 30, 0);

    [Fact]
    public void First_release_of_the_day_is_number_one()
        => Assert.Equal("2026.12.20.1", CalVer.Next("calver", Day, ["v2026.12.19.3"]));

    [Fact]
    public void A_second_release_on_the_same_date_gets_the_next_number()
        => Assert.Equal("2026.12.20.2", CalVer.Next("calver", Day, ["v2026.12.20.1"]));

    [Fact]
    public void A_release_after_an_old_clock_tag_of_the_same_day_still_sorts_after_it()
    {
        string next = CalVer.Next("calver", Day, ["v2026.12.20.0954"]);
        Assert.Equal("2026.12.20.955", next);
        Assert.True(Version.Parse(next) > Version.Parse("2026.12.20.954"));
    }

    [Fact]
    public void Installer_versions_stay_under_255_and_count_per_day()
    {
        Assert.Equal("26.12.2001.0", CalVer.Next("short", Day, ["v26.12.1820.0"]));
        Assert.Equal("26.12.2002.0", CalVer.Next("short", Day, ["v26.12.2001.0"]));
        Assert.Equal("26.12.2015.0", CalVer.Next("short", Day, ["v26.12.2014.0"]));
    }

    [Fact]
    public void Three_part_apps_keep_the_day_version_and_add_a_fourth_number_only_when_needed()
    {
        Assert.Equal("26.12.20", CalVer.Next("day", Day, ["v26.12.16"]));
        Assert.Equal("26.12.20.1", CalVer.Next("day", Day, ["v26.12.20"]));
        Assert.Equal("26.12.20.2", CalVer.Next("day", Day, ["v26.12.20", "v26.12.20.1"]));
    }

    [Fact]
    public void Every_next_version_is_higher_than_the_ones_before()
    {
        foreach (string scheme in new[] { "calver", "short", "day" })
        {
            var tags = new List<string>();
            Version? last = null;
            for (int i = 0; i < 5; i++)
            {
                string v = CalVer.Next(scheme, Day, tags);
                Version parsed = Version.Parse(v);
                if (last is not null) Assert.True(parsed > last, $"{scheme}: {v} is not above {last}");
                last = parsed;
                tags.Add("v" + v);
            }
        }
    }
}
