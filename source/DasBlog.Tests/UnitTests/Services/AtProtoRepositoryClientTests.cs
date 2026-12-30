using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.AtProto;
using DasBlog.Web.Services;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class AtProtoRepositoryClientTests
	{
		[Theory]
		[InlineData("http://example.com/")]
		[InlineData("https://user@example.com/")]
		[InlineData("https://example.com/path")]
		[InlineData("https://example.com/?query=1")]
		public async Task CreateSessionAsync_InvalidServer_DoesNotSendCredentials(string pds)
		{
			var handler = new FakeHandler();
			using var http = new HttpClient(handler);
			var client = new AtProtoRepositoryClient(http);

			await Assert.ThrowsAsync<ArgumentException>(() => client.CreateSessionAsync(pds, "alice", "test-password", CancellationToken.None));
			Assert.Empty(handler.Requests);
		}

		[Fact]
		public async Task PutRecordAsync_AuthenticatedSession_SendsDeterministicRecord()
		{
			var handler = new FakeHandler();
			handler.Responses.Enqueue("{\"did\":\"did:plc:abc\",\"accessJwt\":\"test-token\"}");
			handler.Responses.Enqueue("{\"uri\":\"at://did:plc:abc/app.bsky.feed.post/key\",\"cid\":\"test-cid\"}");
			using var http = new HttpClient(handler);
			var client = new AtProtoRepositoryClient(http);
			var session = await client.CreateSessionAsync("https://pds.example/", "alice", "test-password", CancellationToken.None);

			var result = await client.PutRecordAsync(session, "app.bsky.feed.post", "key", new { text = "Hello" }, CancellationToken.None);

			Assert.Equal("at://did:plc:abc/app.bsky.feed.post/key", result.Uri);
			Assert.Equal("test-cid", result.Cid);
			Assert.Null(handler.Requests[0].Authorization);
			Assert.Equal("Bearer test-token", handler.Requests[1].Authorization);
			Assert.Equal("https://pds.example/xrpc/com.atproto.repo.putRecord", handler.Requests[1].Url);
			using var body = JsonDocument.Parse(handler.Requests[1].Body);
			Assert.Equal("did:plc:abc", body.RootElement.GetProperty("repo").GetString());
			Assert.Equal("key", body.RootElement.GetProperty("rkey").GetString());
			Assert.Equal("Hello", body.RootElement.GetProperty("record").GetProperty("text").GetString());
		}

		[Fact]
		public async Task PutRecordAsync_UnexpectedUri_RejectsResponse()
		{
			var handler = new FakeHandler();
			handler.Responses.Enqueue("{\"did\":\"did:plc:abc\",\"accessJwt\":\"test-token\"}");
			handler.Responses.Enqueue("{\"uri\":\"at://did:plc:other/app.bsky.feed.post/key\",\"cid\":\"test-cid\"}");
			using var http = new HttpClient(handler);
			var client = new AtProtoRepositoryClient(http);
			var session = await client.CreateSessionAsync("https://pds.example/", "alice", "test-password", CancellationToken.None);

			await Assert.ThrowsAsync<JsonException>(() => client.PutRecordAsync(session, "app.bsky.feed.post", "key", new { text = "Hello" }, CancellationToken.None));
		}

		[Fact]
		public async Task CreateSessionAsync_InvalidDid_RejectsResponse()
		{
			var handler = new FakeHandler();
			handler.Responses.Enqueue("{\"did\":\"not-a-did\",\"accessJwt\":\"test-token\"}");
			using var http = new HttpClient(handler);
			var client = new AtProtoRepositoryClient(http);

			await Assert.ThrowsAsync<JsonException>(() => client.CreateSessionAsync("https://pds.example/", "alice", "test-password", CancellationToken.None));
		}

		[Theory]
		[InlineData("{\"error\":\"InvalidRequest\",\"message\":\"secret-token\"}", "InvalidRequest")]
		[InlineData("{\"error\":\"secret-token\"}", null)]
		[InlineData("not-json secret-token", null)]
		public async Task CreateRecordAsync_RemoteFailure_ReportsStatusWithoutResponseSecrets(string response, string expectedCode)
		{
			var handler = new FakeHandler();
			handler.Responses.Enqueue("{\"did\":\"did:plc:abc\",\"accessJwt\":\"test-token\"}");
			handler.Responses.Enqueue(response);
			handler.StatusCodes.Enqueue(HttpStatusCode.OK);
			handler.StatusCodes.Enqueue(HttpStatusCode.BadRequest);
			using var http = new HttpClient(handler);
			var client = new AtProtoRepositoryClient(http);
			var session = await client.CreateSessionAsync("https://pds.example/", "alice", "test-password", CancellationToken.None);

			var error = await Assert.ThrowsAsync<AtprotoRequestException>(() => client.CreateRecordAsync(session, "app.bsky.feed.generator", "key", new { }, CancellationToken.None));

			Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
			Assert.Equal("create Bluesky feed", error.Operation);
			Assert.Equal(expectedCode, error.ErrorCode);
			Assert.DoesNotContain("secret-token", error.Message);
		}

		[Fact]
		public async Task GetRecordAsync_RecordNotFound_ReturnsNull()
		{
			var handler = new FakeHandler();
			handler.Responses.Enqueue("{\"did\":\"did:plc:abc\",\"accessJwt\":\"test-token\"}");
			handler.Responses.Enqueue("{\"error\":\"RecordNotFound\"}");
			handler.StatusCodes.Enqueue(HttpStatusCode.OK);
			handler.StatusCodes.Enqueue(HttpStatusCode.BadRequest);
			using var http = new HttpClient(handler);
			var client = new AtProtoRepositoryClient(http);
			var session = await client.CreateSessionAsync("https://pds.example/", "alice", "test-password", CancellationToken.None);

			Assert.Null(await client.GetRecordAsync(session, "app.bsky.feed.generator", "key", CancellationToken.None));
		}

		private sealed class FakeHandler : HttpMessageHandler
		{
			public Queue<string> Responses { get; } = new Queue<string>();
			public Queue<HttpStatusCode> StatusCodes { get; } = new Queue<HttpStatusCode>();
			public List<(string Url, string Authorization, string Body)> Requests { get; } = new List<(string, string, string)>();

			protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Requests.Add((request.RequestUri.ToString(), request.Headers.Authorization?.ToString(), request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
				return new HttpResponseMessage(StatusCodes.Count == 0 ? HttpStatusCode.OK : StatusCodes.Dequeue()) { Content = new StringContent(Responses.Dequeue(), Encoding.UTF8, "application/json") };
			}
		}
	}
}
