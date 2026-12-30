using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Web.Services;
using DasBlog.Web.Services.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class BlueskyRepliesServiceTests
	{
		private const string PostUri = "at://did:plc:abc/app.bsky.feed.post/root";

		[Fact]
		public async Task GetRepliesAsync_ValidThread_FiltersBlockedAndMutedAuthorsAndCachesResponse()
		{
			const string json = """
				{"thread":{"$type":"app.bsky.feed.defs#threadViewPost","post":{"replyCount":2},"replies":[
				  {"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:abc/app.bsky.feed.post/one","author":{"did":"did:plc:abc","handle":"alice.bsky.social","avatar":"https://cdn.bsky.app/avatar.jpg"},"record":{"text":"<script>unsafe</script>","createdAt":"2026-01-02T03:04:05Z"}},"replies":[
					{"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:abc/app.bsky.feed.post/site-reply","author":{"did":"did:plc:abc","handle":"alice.bsky.social","avatar":"https://cdn.bsky.app/nested-avatar.jpg"},"record":{"text":"my reply to reply"}}},
					{"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:ghi/app.bsky.feed.post/other-reply","author":{"did":"did:plc:ghi","handle":"carol.bsky.social"},"record":{"text":"someone else's nested reply"}}}
				  ]}, {"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:def/app.bsky.feed.post/blocked","author":{"did":"did:plc:def","handle":"blocked.bsky.social"},"record":{"text":"blocked reply"}}}, {"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:ghi/app.bsky.feed.post/muted","author":{"did":"did:plc:ghi","handle":"muted.bsky.social"},"record":{"text":"muted reply"}}}, {"$type":"app.bsky.feed.defs#blockedPost"}, {"$type":"app.bsky.feed.defs#threadViewPost","post":null}]}}
				""";
			var handler = new FakeHandler(HttpStatusCode.OK, json);
			using var client = CreateClient(handler);
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = CreateService(client, cache, new FakeReplyFilterProvider("did:plc:abc", ["did:plc:def", "did:plc:ghi"]));

			var result = await service.GetRepliesAsync(PostUri, CancellationToken.None);
			var cached = await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.False(result.Unavailable);
			Assert.Equal(2, result.ReplyCount);
			Assert.Single(result.Replies);
			Assert.True(result.Replies[0].IsConnectedAccount);
			var nestedReply = Assert.Single(result.Replies[0].ChildReplies);
			Assert.True(nestedReply.IsConnectedAccount);
			Assert.Equal("my reply to reply", nestedReply.Text);
			Assert.Equal("https://cdn.bsky.app/nested-avatar.jpg", nestedReply.AvatarUrl);
			Assert.Equal("<script>unsafe</script>", result.Replies[0].Text);
			Assert.Equal("https://cdn.bsky.app/avatar.jpg", result.Replies[0].AvatarUrl);
			Assert.Equal("https://bsky.app/profile/did:plc:abc", result.Replies[0].ProfileUrl);
			Assert.Equal("https://bsky.app/profile/did:plc:abc/post/root", result.PostUrl);
			Assert.Contains("depth=2", handler.LastRequestUri.Query);
			Assert.Same(result, cached);
			Assert.Equal(1, handler.Calls);
		}

		[Fact]
		public async Task GetRepliesAsync_ServiceUnavailable_ReturnsFailureWithoutThrowing()
		{
			var handler = new FakeHandler(HttpStatusCode.ServiceUnavailable, "unavailable");
			using var client = CreateClient(handler);
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = CreateService(client, cache);

			var result = await service.GetRepliesAsync(PostUri, CancellationToken.None);
			await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.True(result.Unavailable);
			Assert.Empty(result.Replies);
			Assert.Equal(1, handler.Calls);
		}

		[Fact]
		public async Task GetRepliesAsync_InvalidPostUri_DoesNotRequestNetwork()
		{
			var handler = new FakeHandler(HttpStatusCode.OK, "{}");
			using var client = CreateClient(handler);
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = CreateService(client, cache);

			var result = await service.GetRepliesAsync("https://example.com/", CancellationToken.None);

			Assert.True(result.Unavailable);
			Assert.Equal(0, handler.Calls);
		}

		[Theory]
		[InlineData("{")]
		[InlineData("[]")]
		[InlineData("{\"thread\":{\"$type\":\"app.bsky.feed.defs#notFoundPost\"}}")]
		public async Task GetRepliesAsync_MalformedOrUnavailableThread_ReturnsUnavailable(string json)
		{
			using var client = CreateClient(new FakeHandler(HttpStatusCode.OK, json));
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = CreateService(client, cache);

			var result = await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.True(result.Unavailable);
			Assert.Empty(result.Replies);
		}

		[Fact]
		public async Task GetRepliesAsync_ReplyFilterPermissionMissing_FailsClosedAndRequiresReconnect()
		{
			var handler = new FakeHandler(HttpStatusCode.OK, "{}");
			using var client = CreateClient(handler);
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = CreateService(client, cache, new FakeReplyFilterProvider(exception: new AtProtoOAuthPermissionException()));

			var result = await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.True(result.Unavailable);
			Assert.True(result.RequiresReconnect);
			Assert.Empty(result.Replies);
			Assert.Equal(0, handler.Calls);
		}

		[Fact]
		public async Task GetRepliesAsync_InvalidSigningKey_ReturnsUnavailableWithoutLoadingReplies()
		{
			var handler = new FakeHandler(HttpStatusCode.OK, "{}");
			using var client = CreateClient(handler);
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var exception = new ArgumentException("The PEM is invalid.", "pem", new CryptographicException("Key import failed."));
			var service = CreateService(client, cache, new FakeReplyFilterProvider(exception: exception));

			var result = await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.True(result.Unavailable);
			Assert.Empty(result.Replies);
			Assert.Equal("https://bsky.app/profile/did:plc:abc/post/root", result.PostUrl);
			Assert.Equal(0, handler.Calls);
		}

		[Fact]
		public async Task GetRepliesAsync_UnexpectedFilterFailure_LogsAndReturnsUnavailable()
		{
			var handler = new FakeHandler(HttpStatusCode.OK, "{}");
			using var client = CreateClient(handler);
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var exception = new NotSupportedException("Unexpected filter error.");
			var logger = new Mock<ILogger<BlueskyRepliesService>>();
			var service = new BlueskyRepliesService(client, cache, new FakeReplyFilterProvider(exception: exception), logger.Object);

			var result = await service.GetRepliesAsync(PostUri, CancellationToken.None);
			await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.True(result.Unavailable);
			Assert.Empty(result.Replies);
			Assert.Equal(0, handler.Calls);
			var invocation = Assert.Single(logger.Invocations);
			Assert.Equal(nameof(ILogger.Log), invocation.Method.Name);
			Assert.Equal(LogLevel.Error, (LogLevel)invocation.Arguments[0]);
			Assert.Null(invocation.Arguments[3]);
			Assert.Contains("Unexpected error loading Bluesky replies: NotSupportedException", invocation.Arguments[2].ToString());
			Assert.DoesNotContain("Unexpected filter error", invocation.Arguments[2].ToString());
		}

		[Fact]
		public async Task GetRepliesAsync_RefreshedReplyFilter_InvalidatesCachedReplies()
		{
			const string json = """
				{"thread":{"$type":"app.bsky.feed.defs#threadViewPost","post":{"replyCount":1},"replies":[
				  {"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:def/app.bsky.feed.post/one","author":{"did":"did:plc:def","handle":"bob.bsky.social"},"record":{"text":"reply"}}}]}}
				""";
			var handler = new FakeHandler(HttpStatusCode.OK, json);
			using var client = CreateClient(handler);
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var filters = new SequencedReplyFilterProvider(
				new AtProtoReplyFilter("did:plc:abc", new HashSet<string>(), Guid.NewGuid()),
				new AtProtoReplyFilter("did:plc:abc", new HashSet<string> { "did:plc:def" }, Guid.NewGuid()));
			var service = CreateService(client, cache, filters);

			var beforeRefresh = await service.GetRepliesAsync(PostUri, CancellationToken.None);
			var afterRefresh = await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.Single(beforeRefresh.Replies);
			Assert.Empty(afterRefresh.Replies);
			Assert.Equal(2, handler.Calls);
		}

		[Fact]
		public async Task GetRepliesAsync_LargeThread_LimitsReturnedReplies()
		{
			const string reply = """
				{"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:abc/app.bsky.feed.post/reply","author":{"did":"did:plc:abc","handle":"alice.bsky.social"},"record":{"text":"reply","createdAt":"invalid"}},"replies":[{"$type":"app.bsky.feed.defs#threadViewPost","post":{"uri":"at://did:plc:abc/app.bsky.feed.post/nested","author":{"did":"did:plc:abc","handle":"alice.bsky.social"},"record":{"text":"nested reply"}}}]}
				""";
			var json = "{\"thread\":{\"$type\":\"app.bsky.feed.defs#threadViewPost\",\"replies\":[" + string.Join(",", Enumerable.Repeat(reply, 205)) + "]}}";
			using var client = CreateClient(new FakeHandler(HttpStatusCode.OK, json));
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = CreateService(client, cache);

			var result = await service.GetRepliesAsync(PostUri, CancellationToken.None);

			Assert.False(result.Unavailable);
			Assert.Equal(10, result.Replies.Count);
			Assert.Equal(20, result.Replies.Sum(reply => 1 + (reply.ChildReplies?.Count ?? 0)));
			Assert.Equal(default, result.Replies[0].CreatedAt);
		}

		[Fact]
		public async Task GetRepliesAsync_CallerCancels_PropagatesCancellation()
		{
			using var client = CreateClient(new FakeHandler(HttpStatusCode.OK, "{}"));
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = CreateService(client, cache);
			using var cancellation = new CancellationTokenSource();
			cancellation.Cancel();

			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetRepliesAsync(PostUri, cancellation.Token));
		}

		private static HttpClient CreateClient(HttpMessageHandler handler) => new HttpClient(handler)
		{
			BaseAddress = new Uri("https://public.api.bsky.app/")
		};

		private static BlueskyRepliesService CreateService(HttpClient client, IMemoryCache cache, IAtProtoReplyFilterProvider replyFilterProvider = null) =>
			new BlueskyRepliesService(client, cache, replyFilterProvider ?? new FakeReplyFilterProvider(), NullLogger<BlueskyRepliesService>.Instance);

		private sealed class FakeReplyFilterProvider : IAtProtoReplyFilterProvider
		{
			private readonly AtProtoReplyFilter replyFilter;
			private readonly Exception exception;

			public FakeReplyFilterProvider(string accountDid = "did:plc:abc", IEnumerable<string> filteredDids = null, Exception exception = null)
			{
				this.replyFilter = new AtProtoReplyFilter(accountDid, new HashSet<string>(filteredDids ?? Array.Empty<string>(), StringComparer.Ordinal));
				this.exception = exception;
			}

			public Task<AtProtoReplyFilter> GetReplyFilterAsync(CancellationToken cancellationToken) => exception == null
				? Task.FromResult(replyFilter)
				: Task.FromException<AtProtoReplyFilter>(exception);
		}

		private sealed class SequencedReplyFilterProvider : IAtProtoReplyFilterProvider
		{
			private readonly Queue<AtProtoReplyFilter> replyFilters;

			public SequencedReplyFilterProvider(params AtProtoReplyFilter[] replyFilters) => this.replyFilters = new Queue<AtProtoReplyFilter>(replyFilters);

			public Task<AtProtoReplyFilter> GetReplyFilterAsync(CancellationToken cancellationToken) => Task.FromResult(replyFilters.Dequeue());
		}

		private sealed class FakeHandler : HttpMessageHandler
		{
			private readonly HttpStatusCode status;
			private readonly string content;
			public int Calls { get; private set; }
			public Uri LastRequestUri { get; private set; }

			public FakeHandler(HttpStatusCode status, string content)
			{
				this.status = status;
				this.content = content;
			}

			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
			{
				Calls++;
				LastRequestUri = request.RequestUri;
				return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") });
			}
		}
	}
}
