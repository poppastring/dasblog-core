using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.AtProto;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Services.Interfaces;
using Duende.IdentityModel.OidcClient;
using idunno.AtProto;
using idunno.AtProto.Authentication;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace DasBlog.Web.Services
{
	public class BlueskyRepliesService
	{
		private readonly HttpClient client;
		private readonly IMemoryCache cache;
		private readonly IAtProtoReplyFilterProvider replyFilterProvider;
		private readonly ILogger<BlueskyRepliesService> logger;
		private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
		private static readonly TimeSpan FailureCacheDuration = TimeSpan.FromMinutes(1);
		private const int MaximumReplies = 20;

		public BlueskyRepliesService(HttpClient client, IMemoryCache cache, IAtProtoReplyFilterProvider replyFilterProvider, ILogger<BlueskyRepliesService> logger)
		{
			this.client = client;
			this.cache = cache;
			this.replyFilterProvider = replyFilterProvider;
			this.logger = logger;
		}

		public async Task<BlueskyRepliesResult> GetRepliesAsync(string postUri, CancellationToken cancellationToken)
		{
			if (!TryGetPostUrl(postUri, out var postUrl))
			{
				ReportFailure("Cannot load Bluesky replies; the configured post AT URI is invalid", new ArgumentException());
				return new BlueskyRepliesResult(null, Array.Empty<BlueskyReply>(), true);
			}

			var cacheKey = "bluesky-replies:" + postUri;
			AtProtoReplyFilter replyFilter = null;
			try
			{
				replyFilter = await replyFilterProvider.GetReplyFilterAsync(cancellationToken);
				cacheKey += ":" + replyFilter.AccountDid + ":" + replyFilter.CacheVersion.ToString("N");
				if (cache.TryGetValue(cacheKey, out BlueskyRepliesResult cached))
				{
					return cached;
				}

				using var response = await client.GetAsync("xrpc/app.bsky.feed.getPostThread?depth=2&parentHeight=0&uri=" + Uri.EscapeDataString(postUri), cancellationToken);
				response.EnsureSuccessStatusCode();
				using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
				using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
				var root = document.RootElement;
				if (!root.TryGetProperty("thread", out var thread) || GetString(thread, "$type") != "app.bsky.feed.defs#threadViewPost")
				{
					throw new JsonException("The Bluesky thread is unavailable or has an invalid response.");
				}

				var replies = new List<BlueskyReply>();
				AddReplies(thread, replies, replyFilter.FilteredDids, replyFilter.AccountDid);
				var replyCount = GetReplyCount(thread);
				var result = new BlueskyRepliesResult(postUrl, replies, false, replyCount);
				cache.Set(cacheKey, result, CacheDuration);
				return result;
			}
			catch (AtProtoOAuthPermissionException exception)
			{
				ReportFailure("Bluesky replies require updated authorization; reconnect the account", exception);
				return new BlueskyRepliesResult(postUrl, Array.Empty<BlueskyReply>(), true, RequiresReconnect: true);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException or ArgumentException or OperationCanceledException or AtProtoException or OAuthException or CredentialException or IOException or UnauthorizedAccessException or CryptographicException)
			{
				ReportFailure("Unable to load Bluesky replies", exception);
				var result = new BlueskyRepliesResult(postUrl, Array.Empty<BlueskyReply>(), true);
				if (replyFilter != null)
				{
					cache.Set(cacheKey, result, FailureCacheDuration);
				}
				return result;
			}
			catch (Exception exception)
			{
				// Replies are optional and must not prevent the article from rendering.
				ReportFailure("Unexpected error loading Bluesky replies", exception);
				return new BlueskyRepliesResult(postUrl, Array.Empty<BlueskyReply>(), true);
			}
		}

		private void ReportFailure(string operation, Exception exception)
		{
			var key = "atproto-diagnostic:" + operation + ":" + AtprotoDiagnostics.Describe(exception);
			if (!cache.TryGetValue(key, out _))
			{
				AtprotoDiagnostics.LogFailure(logger, operation, exception);
				cache.Set(key, true, FailureCacheDuration);
			}
		}

		private static int? GetReplyCount(JsonElement thread)
		{
			return thread.ValueKind == JsonValueKind.Object && thread.TryGetProperty("post", out var post) &&
				post.ValueKind == JsonValueKind.Object && post.TryGetProperty("replyCount", out var count) &&
				count.TryGetInt32(out var value) && value >= 0 ? value : null;
		}

		private static void AddReplies(JsonElement thread, List<BlueskyReply> replies, IReadOnlySet<string> filteredDids, string accountDid)
		{
			if (thread.ValueKind != JsonValueKind.Object || !thread.TryGetProperty("replies", out var children) || children.ValueKind != JsonValueKind.Array)
			{
				return;
			}

			var totalReplies = 0;
			foreach (var child in children.EnumerateArray())
			{
				if (totalReplies >= MaximumReplies)
				{
					return;
				}

				var reply = ParseReply(child, filteredDids, accountDid, connectedAccountOnly: false);
				if (reply == null)
				{
					continue;
				}

				totalReplies++;
				var connectedReplies = new List<BlueskyReply>();
				AddConnectedReplies(child, connectedReplies, filteredDids, accountDid, ref totalReplies);
				replies.Add(reply with { ChildReplies = connectedReplies });
			}
		}

		private static void AddConnectedReplies(JsonElement parent, List<BlueskyReply> replies, IReadOnlySet<string> filteredDids, string accountDid, ref int totalReplies)
		{
			if (!parent.TryGetProperty("replies", out var children) || children.ValueKind != JsonValueKind.Array)
			{
				return;
			}

			foreach (var child in children.EnumerateArray())
			{
				if (totalReplies >= MaximumReplies)
				{
					return;
				}

				var reply = ParseReply(child, filteredDids, accountDid, connectedAccountOnly: true);
				if (reply != null)
				{
					replies.Add(reply);
					totalReplies++;
				}
			}
		}

		private static BlueskyReply ParseReply(JsonElement threadReply, IReadOnlySet<string> filteredDids, string accountDid, bool connectedAccountOnly)
		{
			if (GetString(threadReply, "$type") != "app.bsky.feed.defs#threadViewPost" ||
				!threadReply.TryGetProperty("post", out var post) || post.ValueKind != JsonValueKind.Object ||
				!post.TryGetProperty("author", out var author) || !post.TryGetProperty("record", out var record))
			{
				return null;
			}

			var did = GetString(author, "did");
			var handle = GetString(author, "handle");
			var text = GetString(record, "text");
			var uri = GetString(post, "uri");
			var isConnectedAccount = string.Equals(did, accountDid, StringComparison.Ordinal);
			if (!MetaTags.IsValidAtprotoDid(did) || filteredDids.Contains(did) ||
				(connectedAccountOnly && !isConnectedAccount) || string.IsNullOrEmpty(handle) || text == null || !TryGetPostUrl(uri, out var replyUrl))
			{
				return null;
			}

			var avatar = GetString(author, "avatar");
			if (!Uri.TryCreate(avatar, UriKind.Absolute, out var avatarUri) || avatarUri.Scheme != Uri.UriSchemeHttps ||
				!string.Equals(avatarUri.Host, "cdn.bsky.app", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(avatarUri.UserInfo))
			{
				avatar = null;
			}

			DateTimeOffset.TryParse(GetString(record, "createdAt"), out var created);
			return new BlueskyReply(handle, text, avatar, "https://bsky.app/profile/" + did, replyUrl, created, isConnectedAccount);
		}

		private static string GetString(JsonElement value, string name)
		{
			return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
				? property.GetString() : null;
		}

		private static bool TryGetPostUrl(string uri, out string url)
		{
			url = null;
			if (string.IsNullOrEmpty(uri) || uri.Length > 2048 ||
				!Regex.IsMatch(uri, @"\Aat://[a-zA-Z0-9._:%-]+/app\.bsky\.feed\.post/[a-zA-Z0-9._~:-]+\z", RegexOptions.CultureInvariant))
			{
				return false;
			}

			var parts = uri.Substring(5).Split('/');
			url = "https://bsky.app/profile/" + parts[0] + "/post/" + Uri.EscapeDataString(parts[2]);
			return true;
		}
	}

	public record BlueskyRepliesResult(string PostUrl, IReadOnlyList<BlueskyReply> Replies, bool Unavailable, int? ReplyCount = null, bool RequiresReconnect = false);
	public record BlueskyReply(string Handle, string Text, string AvatarUrl, string ProfileUrl, string PostUrl, DateTimeOffset CreatedAt, bool IsConnectedAccount = false, IReadOnlyList<BlueskyReply> ChildReplies = null);
}
