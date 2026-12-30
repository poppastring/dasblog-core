using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services;
using DasBlog.Services.ActivityLogs;
using DasBlog.Services.AtProto;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.FileManagement;
using DasBlog.Web.Controllers;
using DasBlog.Web.Services;
using Duende.IdentityModel.OidcClient.DPoP;
using idunno.AtProto.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Xunit;

namespace DasBlog.Test.Integration
{
	public sealed class AtProtoOAuthTests
	{
		[Fact]
		public async Task OAuthSession_RestartAndRepositoryWrites_UsesPersistedDpopCredentials()
		{
			var directory = Path.Combine(Path.GetTempPath(), "dasblog-oauth-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory);
			try
			{
				var configuration = new ConfigurationBuilder().Build();
				var paths = new DasBlogPathResolver(directory, "Test", configuration);
				var keyDirectory = Directory.CreateDirectory(Path.Combine(directory, "keys"));
				var protection = DataProtectionProvider.Create(keyDirectory);
				var store = new AtProtoOAuthStore(paths, protection, new AtomicFileWriter());
				var clientKey = store.GetSigningKey();
				var storedKey = File.ReadAllText(Path.Combine(paths.ContentFolderPath, ".atproto", "oauth", "client-key.dat"));
				var unprotectedKey = protection.CreateProtector("DasBlog.AtProto.OAuth.v1").Unprotect(storedKey);
				Assert.StartsWith("-----BEGIN EC PRIVATE KEY-----", unprotectedKey);
				Assert.DoesNotContain("PRIVATE KEY", storedKey);
				var token = CreateToken("did:plc:abcdefghijklmnopqrstuvwx");
				var credentials = new DPoPAccessCredentials(new Uri("https://pds.example"), token, "secret-refresh", JsonWebKeys.CreateECDsaJson(), "initial-nonce")
				{
					OAuthClientId = "https://example.com/atproto/oauth/client-metadata.json",
					RequestedScope = "atproto repo:app.bsky.feed.post rpc:app.bsky.graph.getBlocks?aud=did:web:api.bsky.app%23bsky_appview rpc:app.bsky.graph.getMutes?aud=did:web:api.bsky.app%23bsky_appview",
					ClientSigningKeyId = clientKey.KeyId,
					DPoPNonces = new Dictionary<string, string> { ["https://pds.example"] = "initial-nonce" }
				};
				store.Save(credentials);
				var encrypted = File.ReadAllText(Path.Combine(paths.ContentFolderPath, ".atproto", "oauth", "session.dat"));
				Assert.DoesNotContain("secret-refresh", encrypted);
				Assert.DoesNotContain(token, encrypted);

				var restartedStore = new AtProtoOAuthStore(paths, DataProtectionProvider.Create(keyDirectory), new AtomicFileWriter());
				Assert.Equal(clientKey.ToPublicJwk(), restartedStore.GetSigningKey().ToPublicJwk());
				Assert.Equal("secret-refresh", restartedStore.Load().RefreshToken);
				var settings = new Mock<IDasBlogSettings>();
				settings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig { Root = "https://example.com/", Title = "Example", EnableBlueskyFeed = true });
				settings.SetupGet(s => s.MetaTags).Returns(new MetaTags
				{
					BlueskyFeedUri = "at://did:plc:abcdefghijklmnopqrstuvwx/app.bsky.feed.generator/dasblog-example-com",
					BlueskyFeedServiceDid = "did:web:example.com"
				});
				using var connection = new AtProtoConnection(settings.Object, restartedStore);
				var session = await connection.ConnectAsync(CancellationToken.None);
				Assert.Equal("did:plc:abcdefghijklmnopqrstuvwx", session.Did);

				var handler = new DpopPdsHandler();
				using var http = new HttpClient(handler);
				var repository = new AtProtoRepositoryClient(http);
				var missing = await repository.GetRecordAsync(session, "app.bsky.feed.post", "one", CancellationToken.None);
				Assert.Null(missing);
				using var cache = new MemoryCache(new MemoryCacheOptions());
				var replyFilterProvider = new AtProtoReplyFilterProvider(connection, repository, cache);
				var replyFilter = await replyFilterProvider.GetReplyFilterAsync(CancellationToken.None);
				Assert.Equal(4, replyFilter.FilteredDids.Count);
				Assert.Contains("did:plc:abcdefghijklmnopqrstuvwx", replyFilter.FilteredDids);
				Assert.Contains("did:plc:bbbbbbbbbbbbbbbbbbbbbbbb", replyFilter.FilteredDids);
				Assert.Contains("did:plc:cccccccccccccccccccccccc", replyFilter.FilteredDids);
				Assert.Contains("did:plc:dddddddddddddddddddddddd", replyFilter.FilteredDids);
				Assert.True(handler.SawAppViewProxy);
				Assert.True(handler.SawMutesProxy);
				var created = await repository.CreateRecordAsync(session, "app.bsky.feed.post", "one", new JsonObject { ["$type"] = "app.bsky.feed.post", ["text"] = "hello" }, CancellationToken.None);
				Assert.Equal("at://did:plc:abcdefghijklmnopqrstuvwx/app.bsky.feed.post/one", created.Uri);
				Assert.Equal("hello", handler.WrittenRecord["text"].GetValue<string>());
				Assert.True(handler.SawDpop);
				Assert.True(handler.ChallengeRetried);
				Assert.Equal("rotated-nonce", restartedStore.Load().DPoPNonces["https://pds.example"]);
				var blob = await repository.UploadImageAsync(session, new AtProtoImage([1, 2, 3], "image/png"), CancellationToken.None);
				Assert.Equal("image/png", blob["mimeType"].GetValue<string>());
				Assert.Equal(new byte[] { 1, 2, 3 }, handler.UploadedBytes);

				handler.RejectNextWrite = true;
				var publisher = new AtProtoFeedPublisher(settings.Object, connection, repository);
				var failure = await Assert.ThrowsAsync<AtprotoRequestException>(() => publisher.PublishAsync(CancellationToken.None));
				Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
				Assert.Equal("create Bluesky feed", failure.Operation);
				Assert.Equal("InvalidRequest", failure.ErrorCode);
				Assert.DoesNotContain("secret-token", failure.Message);

				handler.RejectNextWrite = true;
				var log = new CaptureLogger<AtProtoController>();
				var controller = new AtProtoController(connection, publisher, log)
				{
					TempData = new TempDataDictionary(new DefaultHttpContext(), Mock.Of<ITempDataProvider>())
				};
				await controller.PublishFeed(CancellationToken.None);
				Assert.Contains("Could not publish", Assert.IsType<string>(controller.TempData["ErrorMessage"]));
				var line = "2026-12-30 03:44:24.739 +00:00 [Error] DasBlog.Web.Controllers.AtProtoController: " + Assert.Single(log.Messages);
				var (parsed, activity) = new EventLineParser().Parse(line);
				Assert.True(parsed);
				Assert.Contains("create Bluesky feed, HTTP 400, InvalidRequest", activity.HtmlMessage);
				Assert.DoesNotContain("secret-token", activity.HtmlMessage);

				var otherSettings = new Mock<IDasBlogSettings>();
				otherSettings.SetupGet(s => s.SiteConfiguration).Returns(new SiteConfig { Root = "https://other.example/" });
				using var otherSite = new AtProtoConnection(otherSettings.Object, restartedStore);
				await Assert.ThrowsAsync<InvalidOperationException>(() => otherSite.ConnectAsync(CancellationToken.None));
				await Assert.ThrowsAsync<InvalidOperationException>(() => otherSite.DisconnectAsync(CancellationToken.None));
				Assert.Null(restartedStore.Load());
				using var disconnected = new AtProtoConnection(settings.Object, restartedStore);
				await Assert.ThrowsAsync<InvalidOperationException>(() => disconnected.ConnectAsync(CancellationToken.None));
			}
			finally
			{
				Directory.Delete(directory, recursive: true);
			}
		}

		[Fact]
		public async Task OAuthCallback_UnknownState_IsRejected()
		{
			var directory = Path.Combine(Path.GetTempPath(), "dasblog-oauth-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory);
			try
			{
				var paths = new DasBlogPathResolver(directory, "Test", new ConfigurationBuilder().Build());
				var store = new AtProtoOAuthStore(paths, DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(directory, "keys"))), new AtomicFileWriter());
				var settings = new Mock<IDasBlogSettings>();
				using var connection = new AtProtoConnection(settings.Object, store);
				await Assert.ThrowsAsync<InvalidOperationException>(() => connection.CompleteAsync("unknown", "other-browser", "?code=test", CancellationToken.None));
				Assert.Null(store.Load());
			}
			finally
			{
				Directory.Delete(directory, recursive: true);
			}
		}

		private static string CreateToken(string did)
		{
			var header = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
			var payload = Base64UrlEncoder.Encode(JsonSerializer.Serialize(new { sub = did, exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds() }));
			return header + "." + payload + ".AA";
		}

		private sealed class CaptureLogger<T> : ILogger<T>
		{
			public List<string> Messages { get; } = new();
			public IDisposable BeginScope<TState>(TState state) where TState : notnull => null;
			public bool IsEnabled(LogLevel logLevel) => true;
			public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
			{
				Messages.Add(formatter(state, exception));
			}
		}

		private sealed class DpopPdsHandler : HttpMessageHandler
		{
			public bool SawDpop { get; private set; }
			public bool ChallengeRetried { get; private set; }
			public bool SawAppViewProxy { get; private set; }
			public bool SawMutesProxy { get; private set; }
			public bool RejectNextWrite { get; set; }
			public JsonObject WrittenRecord { get; private set; }
			public byte[] UploadedBytes { get; private set; }

			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Assert.Equal("DPoP", request.Headers.Authorization?.Scheme);
				var proof = new JsonWebToken(Assert.Single(request.Headers.GetValues("DPoP")));
				Assert.Equal(request.Method.Method, proof.GetClaim("htm").Value);
				if (!SawDpop)
				{
					SawDpop = true;
					var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { error = "use_dpop_nonce" }) };
					challenge.Headers.Add("DPoP-Nonce", "rotated-nonce");
					challenge.Headers.TryAddWithoutValidation("WWW-Authenticate", "DPoP error=\"use_dpop_nonce\"");
					return challenge;
				}
				Assert.Equal("rotated-nonce", proof.GetClaim("nonce").Value);
				ChallengeRetried = true;
				if (request.RequestUri.AbsolutePath.EndsWith("/app.bsky.graph.getBlocks", StringComparison.Ordinal))
				{
					Assert.Equal("did:web:api.bsky.app#bsky_appview", Assert.Single(request.Headers.GetValues("atproto-proxy")));
					SawAppViewProxy = true;
					return request.RequestUri.Query.Contains("cursor=next", StringComparison.Ordinal)
						? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { blocks = new[] { new { did = "did:plc:bbbbbbbbbbbbbbbbbbbbbbbb" } } }) }
						: new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { blocks = new[] { new { did = "did:plc:abcdefghijklmnopqrstuvwx" } }, cursor = "next" }) };
				}
				if (request.RequestUri.AbsolutePath.EndsWith("/app.bsky.graph.getMutes", StringComparison.Ordinal))
				{
					Assert.Equal("did:web:api.bsky.app#bsky_appview", Assert.Single(request.Headers.GetValues("atproto-proxy")));
					SawMutesProxy = true;
					return request.RequestUri.Query.Contains("cursor=next", StringComparison.Ordinal)
						? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { mutes = new[] { new { did = "did:plc:dddddddddddddddddddddddd" } } }) }
						: new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { mutes = new[] { new { did = "did:plc:cccccccccccccccccccccccc" } }, cursor = "next" }) };
				}
				if (request.Method == HttpMethod.Get)
					return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "RecordNotFound" }) };
				if (request.RequestUri.AbsolutePath.EndsWith(".uploadBlob", StringComparison.Ordinal))
				{
					UploadedBytes = await request.Content.ReadAsByteArrayAsync(cancellationToken);
					return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new JsonObject { ["blob"] = new JsonObject { ["$type"] = "blob", ["mimeType"] = "image/png", ["size"] = UploadedBytes.Length, ["ref"] = new JsonObject { ["$link"] = "test-cid" } } }) };
				}
				if (RejectNextWrite)
				{
					RejectNextWrite = false;
					return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "InvalidRequest", message = "secret-token" }) };
				}
				var body = await request.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
				WrittenRecord = body["record"].AsObject();
				return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { uri = "at://did:plc:abcdefghijklmnopqrstuvwx/app.bsky.feed.post/one", cid = "test-cid" }) };
			}
		}
	}
}
