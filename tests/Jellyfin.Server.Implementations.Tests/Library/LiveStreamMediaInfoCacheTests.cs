using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Server.Implementations.Library;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public sealed class LiveStreamMediaInfoCacheTests
{
    [Theory]
    [InlineData(false, true, 1, false)]
    [InlineData(false, true, 25, true)]
    [InlineData(true, true, 1, false)]
    [InlineData(true, true, 25, true)]
    [InlineData(true, false, 25, false)]
    public async Task AddMediaInfoWithProbe_RespectsLiveCacheLifetime(bool useMediaSourceManager, bool isLiveStream, int ageHours, bool expectProbe)
    {
        const string CacheKey = "test-channel";
        var cacheRoot = Directory.CreateTempSubdirectory();
        var cancellationToken = TestContext.Current.CancellationToken;
        try
        {
            var cacheDirectory = Path.Combine(cacheRoot.FullName, "mediainfo");
            Directory.CreateDirectory(cacheDirectory);
            var cachePath = Path.Combine(cacheDirectory, CacheKey.GetMD5().ToString("N", CultureInfo.InvariantCulture) + ".json");
            var oldInfo = new MediaInfo
            {
                Name = new string('x', 1000),
                MediaStreams = [new MediaStream { Type = MediaStreamType.Audio, Index = 0, Codec = "ac3", BitRate = 384000 }]
            };
            await File.WriteAllTextAsync(cachePath, JsonSerializer.Serialize(oldInfo, JsonDefaults.Options), cancellationToken);
            var cachedAt = DateTime.UtcNow.AddHours(-ageHours);
            File.SetLastWriteTimeUtc(cachePath, cachedAt);

            var newInfo = new MediaInfo
            {
                MediaStreams = [new MediaStream { Type = MediaStreamType.Audio, Index = 0, Codec = "aac", BitRate = 128000 }]
            };
            var encoder = new Mock<IMediaEncoder>();
            encoder.Setup(x => x.GetMediaInfo(It.IsAny<MediaInfoRequest>(), cancellationToken)).ReturnsAsync(newInfo);
            var paths = new Mock<IApplicationPaths>();
            paths.SetupGet(x => x.CachePath).Returns(cacheRoot.FullName);
            var source = new MediaSourceInfo { Path = "http://example.invalid/channel", Protocol = MediaProtocol.Http };
            if (useMediaSourceManager)
            {
                var fixture = new Fixture().Customize(new AutoMoqCustomization());
                fixture.Inject(paths.Object);
                fixture.Inject(encoder.Object);
                using var manager = fixture.Create<MediaSourceManager>();
                await manager.AddMediaInfoWithProbe(source, true, CacheKey, false, isLiveStream, cancellationToken);
            }
            else
            {
                var helper = new LiveStreamHelper(encoder.Object, NullLogger.Instance, paths.Object);
                await helper.AddMediaInfoWithProbe(source, true, CacheKey, false, cancellationToken);
            }

            Assert.Equal(expectProbe ? "aac" : "ac3", Assert.Single(source.MediaStreams).Codec);
            encoder.Verify(x => x.GetMediaInfo(It.IsAny<MediaInfoRequest>(), cancellationToken), expectProbe ? Times.Once() : Times.Never());
            var cached = JsonSerializer.Deserialize<MediaInfo>(await File.ReadAllTextAsync(cachePath, cancellationToken), JsonDefaults.Options);
            Assert.NotNull(cached);
            Assert.Equal(expectProbe ? "aac" : "ac3", Assert.Single(cached.MediaStreams).Codec);
            if (expectProbe)
            {
                Assert.True(File.GetLastWriteTimeUtc(cachePath) > cachedAt);
            }
        }
        finally
        {
            cacheRoot.Delete(true);
        }
    }
}
