using System.Xml.Linq;

namespace EsWe.Tests;

public sealed class FilesAndEsde
{
    private const string XmlRoute = "mounted-library/gamelists/nes/gamelist.xml";
    private const string List = """
        <?xml version="1.0" encoding="utf-8"?>
        <alternativeEmulator><label>PRIVATE-EMULATOR</label></alternativeEmulator>
        <gameList>
          <game id="PRIVATE-ID">
            <path>./Shelf/Sound &amp; Light.nes</path><name>Harbor Signal</name>
            <desc>Listen &amp; <![CDATA[follow <blue>]]></desc>
            <developer>Studio A</developer><publisher>House B</publisher>
            <genre>Puzzle;Music</genre><players>1-2</players><releasedate>19890723T000000</releasedate>
            <playcount>44</playcount><favorite>true</favorite><lastplayed>PRIVATE-TIME</lastplayed>
            <image>file:///PRIVATE-PATH</image><video>https://example.invalid/PRIVATE-URL</video>
          </game>
          <game><path>./Hidden.nes</path><name>PRIVATE-HIDDEN</name></game>
          <game><path>./Absent.nes</path><name>PRIVATE-UNKNOWN</name></game>
        </gameList>
        """;

    [Fact]
    public async Task GamelistProjectsPublicFieldsAndManualClearsOverrideOnlyChangedFields()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/Shelf/Sound & Light.nes", [1, 2, 3]);
        site.Source("roms/nes/Hidden.nes", [4]);
        var xml = site.Source("gamelists/nes/gamelist.xml", Encoding.UTF8.GetBytes(List));
        var before = site.SourceSnapshot();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("other");
        await owner.Api("POST", "mounted-library");
        site.Sql("UPDATE roms SET status=0 WHERE file_name='Hidden.nes'");
        var rom = (await reader.Get("roms")).GetProperty("roms").Single();
        var id = rom.Text("id");
        Assert.Equal("Harbor Signal", rom.Text("gameName"));
        Assert.Equal("Listen & follow <blue>", rom.Text("gameDescription"));
        Assert.Equal("Studio A", rom.Text("gameDeveloper"));
        Assert.Equal("House B", rom.Text("gamePublisher"));
        Assert.Equal("1989-07-23T00:00:00.000Z", rom.Text("gameReleaseDate"));
        Assert.Equal("Puzzle,Music", rom.Text("gameGenres"));
        Assert.Equal(2, rom.GetProperty("gamePlayers").GetInt32());
        Assert.Equal(0, rom.GetProperty("isFavorite").GetInt32());
        Assert.DoesNotContain("PRIVATE", rom.GetRawText());
        Assert.Equal(DBNull.Value, site.Sql("SELECT game_name FROM roms WHERE id=$id", ("$id", id)));
        Assert.Empty((await reader.Get("launch_records")).GetProperty("roms").EnumerateArray());
        var game = await reader.Page($"/library/platform/nes/rom/Shelf%2FSound%20%26%20Light.nes?rom_id={id}");
        game.GetProperty("rom").Is(rom);
        Assert.Equal(id, (await reader.Get("roms/search?query=Harbor")).GetProperty("roms").Single().Text("id"));
        using var exported = await reader.Request("GET", "api/v1/" + XmlRoute);
        var bytes = await exported.Content.ReadAsByteArrayAsync();
        var document = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("PRIVATE", document);
        var root = XElement.Parse(document);
        Assert.Equal("gameList", root.Name.LocalName);
        var entry = Assert.Single(root.Elements());
        Assert.Equal("game", entry.Name.LocalName);
        Assert.Empty(entry.Attributes());
        Assert.Equal(["desc", "developer", "genre", "name", "path", "players", "publisher", "releasedate"],
            entry.Elements().Select(field => field.Name.LocalName).Order(StringComparer.Ordinal));
        Assert.Equal("./Shelf/Sound & Light.nes", entry.Element("path")?.Value);
        Assert.Equal("Harbor Signal", entry.Element("name")?.Value);
        Assert.Equal("Listen & follow <blue>", entry.Element("desc")?.Value);
        Assert.Equal("19890723T000000", entry.Element("releasedate")?.Value);
        Assert.Equal("2", entry.Element("players")?.Value);
        await Ranges(reader, XmlRoute, bytes, "application/xml");
        await owner.Error("GET", "mounted-library/gamelists/unknown/gamelist.xml", 404, "Mounted gamelist not found");
        await owner.Error("GET", FileUrl("gamelists/nes/gamelist.xml"), 404, "File not found");

        var edited = await owner.Api("PATCH", $"roms/{id}",
            Form(("gameName", "Harbor Signal"), ("gameDeveloper", "Repaired"), ("gamePublisher", "")));
        edited.GetProperty("mountedSource").GetProperty("manualMetadataFields").Is(new[] { "gameDeveloper", "gamePublisher" });
        Assert.Equal(before, site.SourceSnapshot());
        File.WriteAllText(xml, List.Replace("Harbor Signal", "Tidal Signal"));
        await owner.Error("GET", XmlRoute, 409, "ES-DE gamelist changed; rescan the mounted library");
        await owner.Api("POST", "mounted-library");
        var fresh = await reader.Get($"roms/{id}");
        Assert.Equal("Tidal Signal", fresh.Text("gameName"));
        Assert.Equal("Repaired", fresh.Text("gameDeveloper"));
        fresh.GetProperty("gamePublisher").Is(null);
        File.WriteAllText(xml, "<gameList><game><path>./Shelf/Sound &amp; Light.nes</path><name>Partial</name></game>");
        var malformed = await owner.Api("POST", "mounted-library");
        Assert.Contains(malformed.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("gamelist"));
        (await reader.Get($"roms/{id}")).GetProperty("gameName").Is(null);
        await reader.Error("GET", XmlRoute, 404, "Mounted gamelist not found");
    }

    [Fact]
    public async Task IndexedEsdeMediaRemainsPrivateAndRangeAddressableUntilARevisionChanges()
    {
        await using var site = new TestSite(mounted: true);
        site.Settings["STORAGE_HOST"] = "https://assets.example.invalid/cabinet/";
        const string stem = "Shelf/灯 & Sound";
        var video = new byte[130_000];
        for (var i = 0; i < video.Length; i++) video[i] = (byte)(i % 251);
        "ftypisom"u8.CopyTo(video.AsSpan(4));
        var pdf = "%PDF-1.7\nOriginal test file\n%%EOF"u8.ToArray();
        var marquee = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAABIAAAAECAIAAAAMI/iGAAAAIElEQVR4nGP4uEtFzCAJgohnM5ChB6GNVDsZyNADZAMAOBVD/0M5064AAAAASUVORK5CYII=");
        var mixed = Convert.FromBase64String("UklGRjYAAABXRUJQVlA4TCoAAAAvC4ABAA/wtd1zwP+EZv5jCWoCgGAu14w7Q0mgChHUieh/LA6UmDSfvgI=");
        var box = Convert.FromBase64String(
            "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAoHBwgHBgoICAgLCgoLDhgQDg0NDh0VFhEYIx8lJCIfIiEmKzcvJik0KSEiMEExNDk7Pj4+" +
            "JS5ESUM8SDc9Pjv/wAALCAADAAQBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAABv/EABsQAQEAAQUAAAAAAAAAAAAAAAECEQAiMUHw/9oACAEBAAA/AGEQROBpFXdS8ue/Gv/Z");
        site.Source($"roms/ps1/{stem}.CHD", [1, 2]);
        site.Source("gamelists/ps1/gamelist.xml", """
            <gameList><game><path>./Shelf/灯 &amp; Sound.CHD</path><name>Night Signals</name>
            <marquee>./marquees/Shelf/灯 &amp; Sound.png</marquee></game></gameList>
            """u8.ToArray());
        var cover = site.Source($"media/ps1/covers/{stem}.png", Png);
        site.Source($"media/ps1/3dboxes/{stem}.JPG", box);
        site.Source($"media/ps1/miximages/{stem}.webp", mixed);
        site.Source($"media/ps1/screenshots/{stem}.PNG", Png);
        site.Source($"media/ps1/videos/{stem}.mp4", video);
        site.Source($"media/ps1/manuals/{stem}.pdf", pdf);
        site.Source($"media/ps1/marquees/{stem}.png", marquee);
        site.Source($"media/psx/covers/{stem}.png", [0]);
        var before = site.SourceSnapshot();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("other");
        using var anonymous = site.Client(null);
        await owner.Api("POST", "mounted-library");
        var rom = (await reader.Get("roms")).GetProperty("roms").Single();
        Assert.Equal("Night Signals", rom.Text("gameName"));
        rom.GetProperty("gameBoxartFileIds").Is(null);
        var media = rom.GetProperty("mountedSource").GetProperty("esde").GetProperty("media");
        Assert.Equal(["covers", "3dboxes", "miximages", "screenshots", "videos", "manuals", "marquees"],
            media.EnumerateArray().Select(file => file.Text("kind")));
        foreach (var file in media.EnumerateArray())
        {
            file.Fields("kind", "fileId");
            Assert.Matches(@"^mounted/esde/[0-9a-f]{64}\.(png|jpg|webp|mp4|pdf)$", file.Text("fileId"));
        }
        var coverUrl = FileUrl(media[0].Text("fileId"));
        var videoUrl = FileUrl(media[4].Text("fileId"));
        var marqueeUrl = FileUrl(media[6].Text("fileId"));
        await anonymous.Error("GET", coverUrl, 400, "Unauthorized");
        await anonymous.Error("GET", marqueeUrl, 400, "Unauthorized");
        await Ranges(reader, coverUrl, Png, "image/png");
        await Ranges(owner, FileUrl(media[1].Text("fileId")), box, "image/jpeg");
        await Ranges(owner, FileUrl(media[2].Text("fileId")), mixed, "image/webp");
        await Ranges(owner, FileUrl(media[3].Text("fileId")), Png, "image/png");
        await Ranges(reader, videoUrl, video, "video/mp4");
        await Ranges(owner, FileUrl(media[5].Text("fileId")), pdf, "application/pdf");
        await Ranges(reader, marqueeUrl, marquee, "image/png");
        await owner.Error("PATCH", $"roms/{rom.Text("id")}", 400, "Mounted ES-DE media cannot be attached or edited",
            Form(("gameThumbnailFileIds", media[0].Text("fileId"))));
        Assert.Equal(before, site.SourceSnapshot());
        File.WriteAllBytes(cover, [.. Png, 7]);
        await owner.Error("GET", coverUrl, 409, "ES-DE media changed; rescan the mounted library");
        await owner.Api("POST", "mounted-library");
        await owner.Error("GET", coverUrl, 404, "File not found");
        var updated = (await reader.Get($"roms/{rom.Text("id")}")).GetProperty("mountedSource")
            .GetProperty("esde").GetProperty("media")[0].Text("fileId");
        Assert.NotEqual(media[0].Text("fileId"), updated);
        await reader.Bytes(FileUrl(updated), [.. Png, 7], "image/png");
        site.Sql("UPDATE roms SET status=0 WHERE id=$id", ("$id", rom.Text("id")));
        await reader.Error("GET", videoUrl, 404, "File not found");
        using var hiddenMarquee = await reader.Request("GET", "api/v1/" + marqueeUrl, null, 404, ("Range", "bytes=0-3"));
        Assert.Null(hiddenMarquee.Headers.Location);
        Assert.Null(hiddenMarquee.Content.Headers.ContentRange);
        JsonElement.Parse(await hiddenMarquee.Content.ReadAsByteArrayAsync()).Is(new { message = "File not found" });
    }

    [Fact]
    public async Task UploadedBytesSupportConditionalRequestsAndStorageHostNeverRedirectsPrivateStates()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var http = site.Client();
        var rom = await http.UploadRom();
        var id = rom.Text("id");
        var file = FileUrl(rom.Text("fileId"));
        await Ranges(http, file, Cartridge(), "application/octet-stream");
        await Ranges(http, $"roms/{id}/content", Cartridge(), "application/octet-stream");
        var empty = await http.UploadRom("Empty.nes", []);
        var emptyUrl = "api/v1/" + FileUrl(empty.Text("fileId"));
        foreach (var method in new[] { "GET", "HEAD" })
        {
            using var zero = await http.Request(method, emptyUrl);
            Assert.Equal(0, zero.Content.Headers.ContentLength);
            Assert.Empty(await zero.Content.ReadAsByteArrayAsync());
            using var range = await http.Request(method, emptyUrl, null, 416, ("Range", "bytes=0-"));
            Assert.Equal("bytes */0", range.Content.Headers.ContentRange?.ToString());
            Assert.Empty(await range.Content.ReadAsByteArrayAsync());
        }
        var state = await http.Api("POST", "states", State(id));
        await site.StopAsync();
        site.Settings["STORAGE_HOST"] = "https://assets.example.invalid/cabinet/";
        await site.StartAsync();
        using var restarted = site.Client();
        using var other = site.Client("other");
        await restarted.Redirect("api/v1/" + file, $"{site.Settings["STORAGE_HOST"]}{rom.Text("fileId")}");
        await other.Error("GET", file, 404, "File not found");
        await restarted.Bytes(FileUrl(state.Text("fileId")), [0, 7, 255, 2]);
        await other.Error("GET", FileUrl(state.Text("fileId")), 404, "File not found");
    }

    private static async Task Ranges(HttpClient http, string endpoint, byte[] bytes, string mime)
    {
        var path = "api/v1/" + endpoint;
        using var full = await http.Request("GET", path);
        full.Private();
        Assert.Equal(mime, full.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(full.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("same-origin", Assert.Single(full.Headers.GetValues("Cross-Origin-Resource-Policy")));
        Assert.Contains("bytes", full.Headers.AcceptRanges);
        Assert.Equal(bytes, await full.Content.ReadAsByteArrayAsync());
        var tag = Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(full.Headers.ETag).Tag;
        using var head = await http.Request("HEAD", path);
        Assert.Equal(tag, head.Headers.ETag?.Tag);
        Assert.Equal(bytes.Length, head.Content.Headers.ContentLength);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        var end = Math.Min(70_000, bytes.Length - 3);
        foreach (var method in new[] { "GET", "HEAD" })
        {
            using var partial = await http.Request(method, path, null, 206,
                ("Range", $"bytes=4-{end}"), ("If-Range", tag));
            partial.Private();
            Assert.Equal($"bytes 4-{end}/{bytes.Length}", partial.Content.Headers.ContentRange?.ToString());
            Assert.Equal(end - 3, partial.Content.Headers.ContentLength);
            Assert.Equal(method == "HEAD" ? [] : bytes[4..(end + 1)], await partial.Content.ReadAsByteArrayAsync());
        }
        using var tail = await http.Request("GET", path, null, 206, ("Range", "bytes=-5"));
        Assert.Equal(bytes[^5..], await tail.Content.ReadAsByteArrayAsync());
        using var open = await http.Request("GET", path, null, 206, ("Range", "bytes=9-"));
        Assert.Equal(bytes[9..], await open.Content.ReadAsByteArrayAsync());
        foreach (var range in new[] { $"bytes={bytes.Length}-", "bytes=1-2,5-7", "bytes=wrong", "bytes=7-3" })
        {
            using var invalid = await http.Request("GET", path, null, 416, ("Range", range));
            Assert.Equal($"bytes */{bytes.Length}", invalid.Content.Headers.ContentRange?.ToString());
            Assert.Empty(await invalid.Content.ReadAsByteArrayAsync());
        }
        using var stale = await http.Request("GET", path, null, 200, ("Range", "bytes=0-1"), ("If-Range", "\"stale\""));
        Assert.Equal(bytes, await stale.Content.ReadAsByteArrayAsync());
        using var wrongUnit = await http.Request("GET", path, null, 200, ("Range", "items=0-1"));
        Assert.Equal(bytes, await wrongUnit.Content.ReadAsByteArrayAsync());
        using var cached = await http.Request("GET", path, null, 304, ("If-None-Match", tag));
        Assert.Empty(await cached.Content.ReadAsByteArrayAsync());
    }
}
