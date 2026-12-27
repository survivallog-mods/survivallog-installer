using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SurvivalLog.Installer.Core.Workshop;
using Xunit;

namespace SurvivalLog.Installer.Tests
{
    public class WorkshopMetaClientTests : IDisposable
    {
        private readonly string _tempDir;

        public WorkshopMetaClientTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "SurvivalLog.WorkshopMetaClientTests." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
            }
        }

        [Fact]
        public async Task FetchAndCacheAsync_BatchesOver50IdsAndCachesMetaAndCover()
        {
            var ids = Enumerable.Range(1000, 55).Select(i => i.ToString()).ToList();
            var batchSizes = new List<int>();
            var apiRequests = 0;
            var jpegBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0xFF, 0xD9 };

            var handler = new StubHttpMessageHandler(async (req, ct) =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri.ToString() == WorkshopMetaClient.DetailsApiUrl)
                {
                    Interlocked.Increment(ref apiRequests);
                    Assert.Equal("SurvivalLogWorkshopTool/1.0", req.Headers.UserAgent.ToString());

                    var formText = await req.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var form = ParseFormUrlEncoded(formText);
                    var count = int.Parse(form["itemcount"]);
                    lock (batchSizes)
                    {
                        batchSizes.Add(count);
                    }

                    var details = new JArray();
                    for (var i = 0; i < count; i++)
                    {
                        var id = form[$"publishedfileids[{i}]"];
                        details.Add(new JObject
                        {
                            ["publishedfileid"] = id,
                            ["result"] = 1,
                            ["title"] = $"Mod {id}",
                            ["preview_url"] = $"https://images.example.com/covers/{id}.jpg",
                            ["time_updated"] = 1735000000L + i,
                            ["file_size"] = 2048L + i,
                            ["tags"] = new JArray(new JObject { ["tag"] = "UI" }, new JObject { ["tag"] = "BepInEx" })
                        });
                    }

                    return JsonResponse(new JObject { ["response"] = new JObject { ["publishedfiledetails"] = details } });
                }

                if (req.Method == HttpMethod.Get && req.RequestUri.Host == "images.example.com")
                {
                    return BytesResponse(jpegBytes, "image/jpeg");
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
            using (var client = new WorkshopMetaClient(_tempDir, handler, utcNowProvider: () => now))
            {
                var result = await client.FetchAndCacheAsync(ids.Concat(new[] { "1000", "bad-id", "../evil" }), false, CancellationToken.None);

                Assert.False(result.Offline);
                Assert.Null(result.ErrorMessage);
                Assert.Equal(2, apiRequests);
                Assert.Equal(new[] { 50, 5 }, batchSizes);
                Assert.Equal(55, result.Entries.Count);
                Assert.Equal("Mod 1000", result.Entries["1000"].Title);
                Assert.Equal(new[] { "UI", "BepInEx" }, result.Entries["1000"].Tags);
                Assert.Equal(now, result.Entries["1000"].FetchedAtUtc);
                Assert.Equal("1000.jpg", result.Entries["1000"].CoverFile);

                Assert.True(client.TryResolveCoverFile("1000", out var coverPath, out var contentType));
                Assert.Equal("image/jpeg", contentType);
                Assert.True(File.Exists(coverPath));
                Assert.Equal(jpegBytes, File.ReadAllBytes(coverPath));
            }

            using (var reloaded = new WorkshopMetaClient(_tempDir, handler, utcNowProvider: () => now))
            {
                var snapshot = reloaded.LoadCachedSnapshot();
                Assert.Equal(55, snapshot.Count);
                Assert.Equal("1054.jpg", snapshot["1054"].CoverFile);
                Assert.True(reloaded.TryResolveCoverFile("1054", out _, out var mime));
                Assert.Equal("image/jpeg", mime);
            }
        }

        [Fact]
        public async Task FetchAndCacheAsync_UsesFresh24hCacheUnlessForceRefresh()
        {
            var apiCalls = 0;
            var version = 1;
            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

            var handler = new StubHttpMessageHandler((req, ct) =>
            {
                if (req.Method == HttpMethod.Post)
                {
                    Interlocked.Increment(ref apiCalls);
                    var payload = new JObject
                    {
                        ["response"] = new JObject
                        {
                            ["publishedfiledetails"] = new JArray(new JObject
                            {
                                ["publishedfileid"] = "2001",
                                ["result"] = 1,
                                ["title"] = $"Title V{version}",
                                ["preview_url"] = "https://images.example.com/2001.png",
                                ["time_updated"] = 100L + version,
                                ["file_size"] = 512L
                            })
                        }
                    };
                    return Task.FromResult(JsonResponse(payload));
                }

                return Task.FromResult(BytesResponse(pngBytes, "image/png"));
            });

            var now = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
            using (var client = new WorkshopMetaClient(_tempDir, handler, utcNowProvider: () => now))
            {
                var first = await client.FetchAndCacheAsync(new[] { "2001" }, false, CancellationToken.None);
                Assert.Equal(1, apiCalls);
                Assert.Equal("Title V1", first.Entries["2001"].Title);

                version = 2;
                now = now.AddHours(23).AddMinutes(59);
                var second = await client.FetchAndCacheAsync(new[] { "2001" }, false, CancellationToken.None);
                Assert.Equal(1, apiCalls);
                Assert.Equal("Title V1", second.Entries["2001"].Title);

                var forced = await client.FetchAndCacheAsync(new[] { "2001" }, true, CancellationToken.None);
                Assert.Equal(2, apiCalls);
                Assert.Equal("Title V2", forced.Entries["2001"].Title);

                version = 3;
                now = now.AddHours(24);
                var expired = await client.FetchAndCacheAsync(new[] { "2001" }, false, CancellationToken.None);
                Assert.Equal(3, apiCalls);
                Assert.Equal("Title V3", expired.Entries["2001"].Title);
            }
        }

        [Fact]
        public async Task FetchAndCacheAsync_TimeoutOr500_MarksOfflineAndPreservesExistingCache()
        {
            var jpegBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
            var mode = "ok";

            var handler = new StubHttpMessageHandler((req, ct) =>
            {
                if (req.Method == HttpMethod.Post)
                {
                    if (mode == "500")
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
                    }

                    if (mode == "timeout")
                    {
                        throw new TaskCanceledException("Simulated HTTP timeout");
                    }

                    var payload = new JObject
                    {
                        ["response"] = new JObject
                        {
                            ["publishedfiledetails"] = new JArray(new JObject
                            {
                                ["publishedfileid"] = "3001",
                                ["result"] = 1,
                                ["title"] = "Cached Survivor Mod",
                                ["preview_url"] = "https://images.example.com/3001.jpg",
                                ["time_updated"] = 1735001234L,
                                ["file_size"] = 4096L
                            })
                        }
                    };
                    return Task.FromResult(JsonResponse(payload));
                }

                return Task.FromResult(BytesResponse(jpegBytes, "image/jpeg"));
            });

            var now = new DateTime(2026, 12, 27, 8, 0, 0, DateTimeKind.Utc);
            using (var client = new WorkshopMetaClient(_tempDir, handler, utcNowProvider: () => now))
            {
                var seeded = await client.FetchAndCacheAsync(new[] { "3001" }, false, CancellationToken.None);
                Assert.False(seeded.Offline);
                Assert.Equal("Cached Survivor Mod", seeded.Entries["3001"].Title);
                Assert.Equal("3001.jpg", seeded.Entries["3001"].CoverFile);

                mode = "500";
                var on500 = await client.FetchAndCacheAsync(new[] { "3001" }, true, CancellationToken.None);
                Assert.True(on500.Offline);
                Assert.False(string.IsNullOrWhiteSpace(on500.ErrorMessage));
                Assert.Equal("Cached Survivor Mod", on500.Entries["3001"].Title);
                Assert.Equal("3001.jpg", on500.Entries["3001"].CoverFile);
                Assert.True(client.TryResolveCoverFile("3001", out _, out _));

                mode = "timeout";
                var onTimeout = await client.FetchAndCacheAsync(new[] { "3001" }, true, CancellationToken.None);
                Assert.True(onTimeout.Offline);
                Assert.False(string.IsNullOrWhiteSpace(onTimeout.ErrorMessage));
                Assert.Equal("Cached Survivor Mod", onTimeout.Entries["3001"].Title);
                Assert.Equal("3001.jpg", onTimeout.Entries["3001"].CoverFile);

                var snapshot = client.LoadCachedSnapshot();
                Assert.Equal("Cached Survivor Mod", snapshot["3001"].Title);
                Assert.Equal("3001.jpg", snapshot["3001"].CoverFile);
            }
        }

        [Fact]
        public async Task FetchAndCacheAsync_RejectsHtmlOrOversizedCoverOver5MB()
        {
            var bodyReadOnHeaderRejected = false;
            var handler = new StubHttpMessageHandler((req, ct) =>
            {
                if (req.Method == HttpMethod.Post)
                {
                    var payload = new JObject
                    {
                        ["response"] = new JObject
                        {
                            ["publishedfiledetails"] = new JArray(
                                new JObject
                                {
                                    ["publishedfileid"] = "4001",
                                    ["result"] = 1,
                                    ["title"] = "HTML Cover Mod",
                                    ["preview_url"] = "https://images.example.com/4001-html"
                                },
                                new JObject
                                {
                                    ["publishedfileid"] = "4002",
                                    ["result"] = 1,
                                    ["title"] = "Oversized Stream Mod",
                                    ["preview_url"] = "https://images.example.com/4002-big-stream"
                                },
                                new JObject
                                {
                                    ["publishedfileid"] = "4003",
                                    ["result"] = 1,
                                    ["title"] = "Oversized Header Mod",
                                    ["preview_url"] = "https://images.example.com/4003-big-header"
                                })
                        }
                    };
                    return Task.FromResult(JsonResponse(payload));
                }

                var path = req.RequestUri.AbsolutePath;
                if (path == "/4001-html")
                {
                    var resp = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<html><body>nope</body></html>", Encoding.UTF8, "text/html")
                    };
                    return Task.FromResult(resp);
                }

                if (path == "/4002-big-stream")
                {
                    var content = new StreamContent(new UnboundedLengthStream(WorkshopMetaClient.MaxCoverBytes + 1));
                    content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
                }

                if (path == "/4003-big-header")
                {
                    var content = new StreamContent(new ThrowingReadStream(() => bodyReadOnHeaderRejected = true));
                    content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                    content.Headers.ContentLength = WorkshopMetaClient.MaxCoverBytes + 10;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            using (var client = new WorkshopMetaClient(_tempDir, handler))
            {
                var result = await client.FetchAndCacheAsync(new[] { "4001", "4002", "4003" }, false, CancellationToken.None);

                Assert.False(result.Offline);
                Assert.Equal("HTML Cover Mod", result.Entries["4001"].Title);
                Assert.Null(result.Entries["4001"].CoverFile);
                Assert.Equal("Oversized Stream Mod", result.Entries["4002"].Title);
                Assert.Null(result.Entries["4002"].CoverFile);
                Assert.Equal("Oversized Header Mod", result.Entries["4003"].Title);
                Assert.Null(result.Entries["4003"].CoverFile);
                Assert.False(bodyReadOnHeaderRejected);

                Assert.False(client.TryResolveCoverFile("4001", out _, out _));
                Assert.False(client.TryResolveCoverFile("4002", out _, out _));
                Assert.False(client.TryResolveCoverFile("4003", out _, out _));

                var coversDir = Path.Combine(_tempDir, "covers");
                if (Directory.Exists(coversDir))
                {
                    Assert.Empty(Directory.GetFiles(coversDir));
                }
            }
        }

        [Fact]
        public void TryResolveCoverFile_RejectsNonNumericOrTraversalId()
        {
            var coversDir = Path.Combine(_tempDir, "covers");
            Directory.CreateDirectory(coversDir);
            File.WriteAllText(Path.Combine(_tempDir, "meta.json"), "{}");
            File.WriteAllBytes(Path.Combine(coversDir, "12345.jpg"), new byte[] { 1, 2, 3 });

            using (var client = new WorkshopMetaClient(_tempDir, new StubHttpMessageHandler((r, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))))
            {
                Assert.False(client.TryResolveCoverFile("../meta", out _, out _));
                Assert.False(client.TryResolveCoverFile("..\\meta", out _, out _));
                Assert.False(client.TryResolveCoverFile("123/456", out _, out _));
                Assert.False(client.TryResolveCoverFile("", out _, out _));
                Assert.False(client.TryResolveCoverFile(null, out _, out _));
                Assert.False(client.TryResolveCoverFile("abc", out _, out _));
                Assert.False(client.TryResolveCoverFile(" 12345", out _, out _));

                Assert.True(client.TryResolveCoverFile("12345", out var path, out var mime));
                Assert.Equal("image/jpeg", mime);
                Assert.EndsWith("12345.jpg", path);
            }
        }

        [Fact]
        public void LoadCachedSnapshot_CorruptMetaJson_ReturnsEmptyWithoutThrowing()
        {
            var metaPath = Path.Combine(_tempDir, "meta.json");
            using (var client = new WorkshopMetaClient(_tempDir, new StubHttpMessageHandler((r, ct) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)))))
            {
                File.WriteAllText(metaPath, "{ truncated json", Encoding.UTF8);
                Assert.Empty(client.LoadCachedSnapshot());

                File.WriteAllText(metaPath, "[]", Encoding.UTF8);
                Assert.Empty(client.LoadCachedSnapshot());

                File.WriteAllText(metaPath, string.Empty, Encoding.UTF8);
                Assert.Empty(client.LoadCachedSnapshot());
            }
        }

        [Fact]
        public async Task FetchAndCacheAsync_ConcurrentDisjointCalls_PreserveBothEntriesInMetaJson()
        {
            var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            var handler = new StubHttpMessageHandler(async (req, ct) =>
            {
                if (req.Method == HttpMethod.Post)
                {
                    var form = ParseFormUrlEncoded(await req.Content.ReadAsStringAsync().ConfigureAwait(false));
                    var id = form["publishedfileids[0]"];
                    await Task.Delay(50, ct).ConfigureAwait(false);
                    var payload = new JObject
                    {
                        ["response"] = new JObject
                        {
                            ["publishedfiledetails"] = new JArray(new JObject
                            {
                                ["publishedfileid"] = id,
                                ["result"] = 1,
                                ["title"] = $"Concurrent {id}",
                                ["preview_url"] = $"https://images.example.com/{id}.png"
                            })
                        }
                    };
                    return JsonResponse(payload);
                }

                return BytesResponse(pngBytes, "image/png");
            });

            using (var client = new WorkshopMetaClient(_tempDir, handler))
            {
                var taskA = client.FetchAndCacheAsync(new[] { "5001" }, false, CancellationToken.None);
                var taskB = client.FetchAndCacheAsync(new[] { "5002" }, false, CancellationToken.None);
                var results = await Task.WhenAll(taskA, taskB);

                Assert.False(results[0].Offline);
                Assert.False(results[1].Offline);

                var snapshot = client.LoadCachedSnapshot();
                Assert.Equal(2, snapshot.Count);
                Assert.Equal("Concurrent 5001", snapshot["5001"].Title);
                Assert.Equal("Concurrent 5002", snapshot["5002"].Title);

                var diskJson = JObject.Parse(File.ReadAllText(Path.Combine(_tempDir, "meta.json"), Encoding.UTF8));
                Assert.NotNull(diskJson["5001"]);
                Assert.NotNull(diskJson["5002"]);
            }
        }

        [Fact]
        public async Task FetchAndCacheAsync_StalledCoverStreamIgnoringToken_AbortsViaResponseDispose()
        {
            var stalledStream = new StalledIgnoreTokenStream();
            var handler = new StubHttpMessageHandler((req, ct) =>
            {
                if (req.Method == HttpMethod.Post)
                {
                    var payload = new JObject
                    {
                        ["response"] = new JObject
                        {
                            ["publishedfiledetails"] = new JArray(new JObject
                            {
                                ["publishedfileid"] = "6001",
                                ["result"] = 1,
                                ["title"] = "Stalled Cover Mod",
                                ["preview_url"] = "https://images.example.com/6001.png"
                            })
                        }
                    };
                    return Task.FromResult(JsonResponse(payload));
                }

                var content = new StreamContent(stalledStream);
                content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            });

            using (var client = new WorkshopMetaClient(_tempDir, handler, timeout: TimeSpan.FromMilliseconds(200)))
            {
                var fetchTask = client.FetchAndCacheAsync(new[] { "6001" }, false, CancellationToken.None);
                var completed = await Task.WhenAny(fetchTask, Task.Delay(TimeSpan.FromSeconds(3)));
                Assert.Same(fetchTask, completed);

                var result = await fetchTask;
                Assert.False(result.Offline);
                Assert.True(stalledStream.Disposed);
                Assert.Equal("Stalled Cover Mod", result.Entries["6001"].Title);
                Assert.Null(result.Entries["6001"].CoverFile);
                Assert.False(client.TryResolveCoverFile("6001", out _, out _));
            }
        }

        [Fact]
        public async Task FetchAndCacheAsync_MalformedNonObjectResponse_MarksOfflineWithoutThrowing()
        {
            var handler = new StubHttpMessageHandler((req, ct) =>
                Task.FromResult(JsonResponse(new JObject { ["response"] = "not-an-object" })));

            using (var client = new WorkshopMetaClient(_tempDir, handler))
            {
                var result = await client.FetchAndCacheAsync(new[] { "7001" }, false, CancellationToken.None);
                Assert.True(result.Offline);
                Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
                Assert.Empty(result.Entries);
            }
        }

        private sealed class StalledIgnoreTokenStream : Stream
        {
            private readonly TaskCompletionSource<int> _readTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            public bool Disposed { get; private set; }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                // Intentionally ignore cancellationToken to match net48 ConnectStream behavior.
                return _readTcs.Task;
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Flush() => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                Disposed = true;
                _readTcs.TrySetException(new ObjectDisposedException(nameof(StalledIgnoreTokenStream)));
                base.Dispose(disposing);
            }
        }

        private static HttpResponseMessage JsonResponse(JObject payload)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload.ToString(), Encoding.UTF8, "application/json")
            };
        }

        private static HttpResponseMessage BytesResponse(byte[] bytes, string mediaType)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        private static Dictionary<string, string> ParseFormUrlEncoded(string form)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in form.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = part.IndexOf('=');
                if (idx <= 0)
                {
                    continue;
                }

                var key = Uri.UnescapeDataString(part.Substring(0, idx).Replace('+', ' '));
                var val = Uri.UnescapeDataString(part.Substring(idx + 1).Replace('+', ' '));
                map[key] = val;
            }

            return map;
        }

        private sealed class StubHttpMessageHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

            public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
            {
                _responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return _responder(request, cancellationToken);
            }
        }

        private sealed class UnboundedLengthStream : Stream
        {
            private long _remaining;

            public UnboundedLengthStream(long totalBytes)
            {
                _remaining = totalBytes;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (_remaining <= 0)
                {
                    return 0;
                }

                var toRead = (int)Math.Min(count, _remaining);
                _remaining -= toRead;
                return toRead;
            }

            public override void Flush() => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private sealed class ThrowingReadStream : Stream
        {
            private readonly Action _onRead;

            public ThrowingReadStream(Action onRead)
            {
                _onRead = onRead;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                _onRead();
                throw new InvalidOperationException("Body stream must not be read when Content-Length exceeds limit.");
            }

            public override void Flush() => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
