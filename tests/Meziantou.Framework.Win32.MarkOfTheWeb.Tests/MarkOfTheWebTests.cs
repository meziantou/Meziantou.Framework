using Meziantou.Xunit;

namespace Meziantou.Framework.Win32.Tests;

public sealed class MarkOfTheWebTests
{
    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ReadmeExample_Usage()
    {
        #region MarkOfTheWeb_Usage
        var path = Path.GetTempFileName();

        // Add the Mark of the Web to a file
        MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, referrerUrl: "https://example.com/", hostUrl: "https://example.com/file.zip");

        // Get the zone Windows assigns to a file
        var zone = MarkOfTheWeb.GetFileZone(path);
        Assert.Equal(UrlZone.Internet, zone);

        // Check whether a file comes from the Internet or Restricted Sites zones
        Assert.True(MarkOfTheWeb.IsUntrusted(path));

        // Read what the Zone.Identifier stream records
        var zoneIdentifier = MarkOfTheWeb.GetFileZoneIdentifier(path); // null when the file has no Mark of the Web
        Assert.NotNull(zoneIdentifier);
        Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
        Assert.Equal("https://example.com/file.zip", zoneIdentifier.HostUrl);
        Assert.Equal("https://example.com/", zoneIdentifier.ReferrerUrl);

        // Read the raw content of the Zone.Identifier stream
        var content = MarkOfTheWeb.GetFileZoneContent(path);
        Assert.Equal("""
            [ZoneTransfer]
            ZoneId=3
            ReferrerUrl=https://example.com/
            HostUrl=https://example.com/file.zip

            """, content, ignoreLineEndingDifferences: true);

        // Remove the Mark of the Web from a file
        MarkOfTheWeb.RemoveFileZone(path);
        Assert.Null(MarkOfTheWeb.GetFileZoneIdentifier(path));
        #endregion

        File.Delete(path);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void DocumentationExample()
    {
        #region MarkOfTheWeb_SetGetRemove
        var path = Path.GetTempFileName();

        // Add the Mark of the Web to a file
        MarkOfTheWeb.SetFileZone(path, UrlZone.Internet);

        // Get the zone of a file
        var zone = MarkOfTheWeb.GetFileZone(path);
        Assert.Equal(UrlZone.Internet, zone);

        // Remove the Mark of the Web from a file
        MarkOfTheWeb.RemoveFileZone(path);
        Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
        #endregion

        File.Delete(path);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void Get()
    {
        var path = Path.GetTempFileName();
        try
        {
            Assert.Equal(UrlZone.LocalMachine, MarkOfTheWeb.GetFileZone(path));
            Assert.False(MarkOfTheWeb.IsUntrusted(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void Set_Get()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet);

            var zoneContent = MarkOfTheWeb.GetFileZoneContent(path);
            Assert.NotNull(zoneContent);
            Assert.Equal("[ZoneTransfer]\nZoneId=3\n", zoneContent.ReplaceLineEndings("\n"));
            Assert.Equal(UrlZone.Internet, MarkOfTheWeb.GetFileZone(path));
            Assert.True(MarkOfTheWeb.IsUntrusted(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(ApartmentState.MTA)]
    [InlineData(ApartmentState.STA)]
    public void GetFileZone_WorksOnAThreadThatHasNotInitializedCom(ApartmentState apartmentState)
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet);

            // A new thread has not used COM yet, so the security manager is created before COM is initialized on it
            UrlZone? zone = null;
            var isUntrusted = false;
            Exception? exception = null;
            var thread = new Thread(() =>
            {
                try
                {
                    zone = MarkOfTheWeb.GetFileZone(path);
                    isUntrusted = MarkOfTheWeb.IsUntrusted(path);
                }
                catch (Exception ex)
                {
                    exception = ex;
                }
            });
            thread.SetApartmentState(apartmentState);
            thread.Start();
            thread.Join();

            Assert.Null(exception);
            Assert.Equal(UrlZone.Internet, zone);
            Assert.True(isUntrusted);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void Set_Delete()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet);
            var zoneContent = MarkOfTheWeb.GetFileZoneContent(path);
            Assert.NotNull(zoneContent);
            Assert.NotEmpty(zoneContent);

            MarkOfTheWeb.RemoveFileZone(path);
            Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
            Assert.Equal(UrlZone.LocalMachine, MarkOfTheWeb.GetFileZone(path));
            Assert.False(MarkOfTheWeb.IsUntrusted(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void RemoveFileZone_DoesNothing_WhenTheFileHasNoZoneInformation()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.RemoveFileZone(path);

            Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void RemoveFileZone_DoesNothing_WhenTheDirectoryDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "missing.txt");

        MarkOfTheWeb.RemoveFileZone(path);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void RemoveFileZone_DoesNothing_WhenTheFileDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".txt");

        MarkOfTheWeb.RemoveFileZone(path);

        Assert.False(File.Exists(path));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void RemoveFileZone_RemovesTheZoneOfAReadOnlyFile_AndKeepsItReadOnly()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet);
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

            MarkOfTheWeb.RemoveFileZone(path);

            Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileZoneContent_ReturnsNull_WhenTheDirectoryDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "missing.txt");

        Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileZoneContent_ReadsTheAsciiStreamWrittenByWindowsAndBrowsers()
    {
        var path = Path.GetTempFileName();
        try
        {
            const string Content = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/file.txt\r\n";
            File.WriteAllBytes(path + ":Zone.Identifier", Encoding.ASCII.GetBytes(Content));

            Assert.Equal(Content, MarkOfTheWeb.GetFileZoneContent(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileZoneContent_ReadsTheUtf16StreamWrittenByEarlierVersions()
    {
        var path = Path.GetTempFileName();
        try
        {
            const string Content = "[ZoneTransfer]\r\nZoneId=3\r\n";
            File.WriteAllBytes(path + ":Zone.Identifier", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Content)]);

            Assert.Equal(Content, MarkOfTheWeb.GetFileZoneContent(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileZoneIdentifier_ReturnsNull_WhenTheFileHasNoZoneInformation()
    {
        var path = Path.GetTempFileName();
        try
        {
            Assert.Null(MarkOfTheWeb.GetFileZoneIdentifier(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileZoneIdentifier_ReadsWhatSetFileZoneWrote()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Untrusted, referrerUrl: "https://example.com/page", hostUrl: "https://example.com/file.txt");

            var zoneIdentifier = MarkOfTheWeb.GetFileZoneIdentifier(path);

            Assert.NotNull(zoneIdentifier);
            Assert.Equal(UrlZone.Untrusted, zoneIdentifier.Zone);
            Assert.Equal("https://example.com/page", zoneIdentifier.ReferrerUrl);
            Assert.Equal("https://example.com/file.txt", zoneIdentifier.HostUrl);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_WritesTheStreamAsAsciiWithoutAByteOrderMark()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, hostUrl: "https://example.com/file.txt");

            var bytes = File.ReadAllBytes(path + ":Zone.Identifier");
            Assert.All(bytes, b => b is >= 0x09 and <= 0x7F);
            Assert.Equal("[ZoneTransfer]\nZoneId=3\nHostUrl=https://example.com/file.txt\n", Encoding.ASCII.GetString(bytes).ReplaceLineEndings("\n"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_PreservesNonAsciiCharactersInUrls()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, hostUrl: "https://example.com/café.txt");

            Assert.Contains("café.txt", MarkOfTheWeb.GetFileZoneContent(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_OmitsEmptyUrls()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, referrerUrl: "", hostUrl: "");

            Assert.Equal("[ZoneTransfer]\nZoneId=3\n", MarkOfTheWeb.GetFileZoneContent(path)!.ReplaceLineEndings("\n"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData("https://example.com/\r\nZoneId=0")]
    [InlineData("https://example.com/\nZoneId=0")]
    [InlineData("https://example.com/\0")]
    public void SetFileZone_ReferrerUrl_RejectsControlCharacters(string referrerUrl)
    {
        var path = Path.GetTempFileName();
        try
        {
            var exception = Assert.Throws<ArgumentException>(() => MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, referrerUrl));
            Assert.Equal("referrerUrl", exception.ParamName);
            Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData("https://example.com/\r\nZoneId=0")]
    [InlineData("https://example.com/\nZoneId=0")]
    [InlineData("https://example.com/\0")]
    public void SetFileZone_HostUrl_RejectsControlCharacters(string hostUrl)
    {
        var path = Path.GetTempFileName();
        try
        {
            var exception = Assert.Throws<ArgumentException>(() => MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, referrerUrl: null, hostUrl));
            Assert.Equal("hostUrl", exception.ParamName);
            Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Characters that MemoryExtensions.EnumerateLines, and some editors, treat as a line break. Windows does not,
    // so a URL can hold them without adding entries to the stream.
    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(0x000B)]
    [InlineData(0x000C)]
    [InlineData(0x0085)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public void SetFileZone_UrlsCannotAddEntries_ThroughOtherLineSeparators(int separator)
    {
        var path = Path.GetTempFileName();
        try
        {
            var hostUrl = "https://example.com/file.txt" + (char)separator + "ReferrerUrl=https://attacker.example/";
            var referrerUrl = "https://example.com/" + (char)separator + "ZoneId=0";
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, referrerUrl, hostUrl);

            var zoneIdentifier = MarkOfTheWeb.GetFileZoneIdentifier(path);
            Assert.NotNull(zoneIdentifier);
            Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
            Assert.Equal(referrerUrl, zoneIdentifier.ReferrerUrl);
            Assert.Equal(hostUrl, zoneIdentifier.HostUrl);
            Assert.Equal(UrlZone.Internet, MarkOfTheWeb.GetFileZone(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ZoneIdentifier.Parse ends a line where Windows does, so GetFileZoneIdentifier reports the entries Windows reads
    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(0x000A, true)]
    [InlineData(0x000D, true)]
    [InlineData(0x000B, false)]
    [InlineData(0x000C, false)]
    [InlineData(0x0085, false)]
    [InlineData(0x2028, false)]
    [InlineData(0x2029, false)]
    public void GetFileZoneIdentifier_EndsLinesWhereWindowsDoes(int separator, bool endsLine)
    {
        var path = Path.GetTempFileName();
        try
        {
            var content = "[ZoneTransfer]\r\nHostUrl=https://example.com/file.txt" + (char)separator + "ZoneId=3\r\n";
            File.WriteAllText(path + ":Zone.Identifier", content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            Assert.Equal(endsLine, MarkOfTheWeb.GetFileZone(path) is UrlZone.Internet);
            Assert.Equal(endsLine ? UrlZone.Internet : UrlZone.Invalid, MarkOfTheWeb.GetFileZoneIdentifier(path)!.Zone);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(UrlZone.Invalid)]
    [InlineData((UrlZone)(-2))]
    [InlineData((UrlZone)5)]
    [InlineData((UrlZone)999)]
    public void SetFileZone_RejectsUndefinedZones(UrlZone zone)
    {
        var path = Path.GetTempFileName();
        try
        {
            var exception = Assert.Throws<ArgumentOutOfRangeException>(() => MarkOfTheWeb.SetFileZone(path, zone));
            Assert.Equal("zone", exception.ParamName);
            Assert.Null(MarkOfTheWeb.GetFileZoneContent(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // UrlZone.Trusted is deliberately absent: Windows resolves the Trusted Sites zone from site
    // membership rather than from a saved-file mark, so a file marked ZoneId=2 reads back as
    // UrlZone.LocalMachine. SetFileZone still accepts it, since the value it writes is well-formed.
    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(UrlZone.LocalMachine)]
    [InlineData(UrlZone.Intranet)]
    [InlineData(UrlZone.Internet)]
    [InlineData(UrlZone.Untrusted)]
    public void SetFileZone_RoundTripsDefinedZones(UrlZone zone)
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, zone);

            Assert.Equal(zone, MarkOfTheWeb.GetFileZone(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_AcceptsTrusted_EvenThoughWindowsResolvesItToLocalMachine()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Trusted);

            Assert.Equal("[ZoneTransfer]\nZoneId=2\n", MarkOfTheWeb.GetFileZoneContent(path)!.ReplaceLineEndings("\n"));
            Assert.Equal(UrlZone.LocalMachine, MarkOfTheWeb.GetFileZone(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_KeepsTheRequestedZone_WhenUrlsAreProvided()
    {
        var path = Path.GetTempFileName();
        try
        {
            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet, referrerUrl: "https://example.com/page", hostUrl: "https://example.com/file.txt");

            Assert.Equal(UrlZone.Internet, MarkOfTheWeb.GetFileZone(path));
            Assert.True(MarkOfTheWeb.IsUntrusted(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_Throws_WhenTheFileDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".txt");

        Assert.Throws<FileNotFoundException>(() => MarkOfTheWeb.SetFileZone(path, UrlZone.Internet));
        Assert.False(File.Exists(path));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_Throws_WhenThePathIsADirectory()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        try
        {
            Assert.Throws<FileNotFoundException>(() => MarkOfTheWeb.SetFileZone(directory.FullName, UrlZone.Internet));
            Assert.Null(MarkOfTheWeb.GetFileZoneContent(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SetFileZone_SetsTheZoneOfAReadOnlyFile_AndKeepsItReadOnly()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);

            MarkOfTheWeb.SetFileZone(path, UrlZone.Internet);

            Assert.Equal(UrlZone.Internet, MarkOfTheWeb.GetFileZone(path));
            Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    // Each name decodes, as a URL, to the name of an unmarked sibling file: "%41" is an escaped 'A',
    // and '#' starts a fragment. Evaluating the decoded path would report the sibling's zone.
    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData("file%41.txt", "fileA.txt")]
    [InlineData("file%23.txt", "file#.txt")]
    [InlineData("file#.txt", "file")]
    public void GetFileZone_EvaluatesFileNamesThatLookLikeUrlEscapes(string markedFileName, string unmarkedFileName)
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        try
        {
            var markedPath = Path.Combine(directory.FullName, markedFileName);
            File.WriteAllBytes(markedPath, []);
            File.WriteAllBytes(Path.Combine(directory.FullName, unmarkedFileName), []);

            MarkOfTheWeb.SetFileZone(markedPath, UrlZone.Internet);

            Assert.Equal(UrlZone.Internet, MarkOfTheWeb.GetFileZone(markedPath));
            Assert.True(MarkOfTheWeb.IsUntrusted(markedPath));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void IsUntrusted_Throws_WhenTheFileDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".txt");

        Assert.Throws<FileNotFoundException>(() => MarkOfTheWeb.IsUntrusted(path));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void IsUntrusted_Throws_WhenThePathIsADirectory()
    {
        var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        try
        {
            Assert.Throws<FileNotFoundException>(() => MarkOfTheWeb.IsUntrusted(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFileZone_ReturnsInvalid_WhenTheFileDoesNotExist()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".txt");

        Assert.Equal(UrlZone.Invalid, MarkOfTheWeb.GetFileZone(path));
    }

    [Fact]
    public void ZoneIdentifier_Parse_ReadsTheZoneTransferSection()
    {
        var zoneIdentifier = ZoneIdentifier.Parse("[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://example.com/page\r\nHostUrl=https://example.com/file.txt\r\n");

        Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
        Assert.Equal("https://example.com/page", zoneIdentifier.ReferrerUrl);
        Assert.Equal("https://example.com/file.txt", zoneIdentifier.HostUrl);
    }

    [Fact]
    public void ZoneIdentifier_Parse_IgnoresCaseWhitespaceByteOrderMarkAndComments()
    {
        var zoneIdentifier = ZoneIdentifier.Parse("\uFEFF; comment\n  [ zonetransfer ]  \n  zoneid = 4 \n\n hosturl = https://example.com/file.txt \n");

        Assert.Equal(UrlZone.Untrusted, zoneIdentifier.Zone);
        Assert.Null(zoneIdentifier.ReferrerUrl);
        Assert.Equal("https://example.com/file.txt", zoneIdentifier.HostUrl);
    }

    [Fact]
    public void ZoneIdentifier_Parse_IgnoresEntriesOutsideTheZoneTransferSection()
    {
        var zoneIdentifier = ZoneIdentifier.Parse("ZoneId=0\n[Other]\nZoneId=1\nHostUrl=https://example.com/other\n[ZoneTransfer]\nZoneId=3\n[Other]\nReferrerUrl=https://example.com/other\n");

        Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
        Assert.Null(zoneIdentifier.ReferrerUrl);
        Assert.Null(zoneIdentifier.HostUrl);
    }

    [Fact]
    public void ZoneIdentifier_Parse_ReportsConflictingEntriesAsAbsent()
    {
        var zoneIdentifier = ZoneIdentifier.Parse("[ZoneTransfer]\nZoneId=3\nHostUrl=https://example.com/a\nZoneId=0\nHostUrl=https://example.com/b\nZoneId=3\n");

        Assert.Equal(UrlZone.Invalid, zoneIdentifier.Zone);
        Assert.Null(zoneIdentifier.HostUrl);
    }

    [Fact]
    public void ZoneIdentifier_Parse_AcceptsRepeatedIdenticalEntries()
    {
        var zoneIdentifier = ZoneIdentifier.Parse("[ZoneTransfer]\nZoneId=3\nZoneId=3\n");

        Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[ZoneTransfer]\n")]
    [InlineData("[ZoneTransfer]\nZoneId=\n")]
    [InlineData("[ZoneTransfer]\nZoneId=Internet\n")]
    [InlineData("[ZoneTransfer\nZoneId=3\n")]
    public void ZoneIdentifier_Parse_ReturnsInvalid_WhenThereIsNoUsableZoneId(string content)
    {
        Assert.Equal(UrlZone.Invalid, ZoneIdentifier.Parse(content).Zone);
    }

    [Fact]
    public void ZoneIdentifier_Parse_KeepsCustomZones()
    {
        Assert.Equal((UrlZone)1000, ZoneIdentifier.Parse("[ZoneTransfer]\nZoneId=1000\n").Zone);
    }

    [Fact]
    public void ZoneIdentifier_Parse_ReportsEmptyUrlsAsAbsent()
    {
        var zoneIdentifier = ZoneIdentifier.Parse("[ZoneTransfer]\nZoneId=3\nReferrerUrl=\nHostUrl= \n");

        Assert.Null(zoneIdentifier.ReferrerUrl);
        Assert.Null(zoneIdentifier.HostUrl);
    }

    [Fact]
    public void ZoneIdentifier_Parse_EndsLinesAtCarriageReturnsAndLineFeeds()
    {
        var zoneIdentifier = ZoneIdentifier.Parse("[ZoneTransfer]\rZoneId=3\r\n\r\nReferrerUrl=https://example.com/page\n\rHostUrl=https://example.com/file.txt");

        Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
        Assert.Equal("https://example.com/page", zoneIdentifier.ReferrerUrl);
        Assert.Equal("https://example.com/file.txt", zoneIdentifier.HostUrl);
    }

    [Theory]
    [InlineData(0x000B)]
    [InlineData(0x000C)]
    [InlineData(0x0085)]
    [InlineData(0x2028)]
    [InlineData(0x2029)]
    public void ZoneIdentifier_Parse_DoesNotEndLinesAtOtherLineSeparators(int separator)
    {
        var hostUrl = "https://example.com/file.txt" + (char)separator + "ReferrerUrl=https://attacker.example/";
        var zoneIdentifier = ZoneIdentifier.Parse("[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=" + hostUrl + (char)separator + "ZoneId=0\r\n");

        Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
        Assert.Null(zoneIdentifier.ReferrerUrl);
        Assert.Equal(hostUrl + (char)separator + "ZoneId=0", zoneIdentifier.HostUrl);
    }

    [Fact]
    public void PlatformGuardDocumentationExample()
    {
        var path = Path.GetTempFileName();

        #region MarkOfTheWeb_PlatformGuard
        static bool IsFromInternet(string path)
        {
            // The package only works on Windows: check the operating system before calling it
            if (!OperatingSystem.IsWindows())
                return false;

            return MarkOfTheWeb.IsUntrusted(path);
        }
        #endregion

        Assert.False(IsFromInternet(path));
        File.Delete(path);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void CopyZoneDocumentationExample()
    {
        var archivePath = Path.GetTempFileName();
        var extractedPath = Path.GetTempFileName();
        MarkOfTheWeb.SetFileZone(archivePath, UrlZone.Internet, referrerUrl: null, hostUrl: "https://example.com/archive.zip");

        #region MarkOfTheWeb_CopyZone
        // Give the files extracted from a downloaded archive the Mark of the Web of the archive
        var zoneIdentifier = MarkOfTheWeb.GetFileZoneIdentifier(archivePath);
        if (zoneIdentifier is { Zone: >= UrlZone.LocalMachine and <= UrlZone.Untrusted })
        {
            MarkOfTheWeb.SetFileZone(extractedPath, zoneIdentifier.Zone, zoneIdentifier.ReferrerUrl, zoneIdentifier.HostUrl);
        }
        #endregion

        Assert.Equal(UrlZone.Internet, MarkOfTheWeb.GetFileZone(extractedPath));
        Assert.Equal("https://example.com/archive.zip", MarkOfTheWeb.GetFileZoneIdentifier(extractedPath)?.HostUrl);
        File.Delete(archivePath);
        File.Delete(extractedPath);
    }

    [Fact]
    public void ParseDocumentationExample()
    {
        #region ZoneIdentifier_Parse
        var zoneIdentifier = ZoneIdentifier.Parse("""
            [ZoneTransfer]
            ZoneId=3
            HostUrl=https://example.com/file.zip
            """);

        Assert.Equal(UrlZone.Internet, zoneIdentifier.Zone);
        Assert.Equal("https://example.com/file.zip", zoneIdentifier.HostUrl);
        Assert.Null(zoneIdentifier.ReferrerUrl);
        #endregion
    }
}
