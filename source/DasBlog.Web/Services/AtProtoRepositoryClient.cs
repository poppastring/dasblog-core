using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.AtProto;
using DasBlog.Services.ConfigFile;
using idunno.AtProto;

namespace DasBlog.Web.Services
{
	public sealed class AtProtoRepositoryClient
	{
		private readonly HttpClient client;

		public AtProtoRepositoryClient(HttpClient client)
		{
			this.client = client;
		}

		public async Task<AtProtoSession> CreateSessionAsync(string pds, string identifier, string appPassword, CancellationToken cancellationToken)
		{
			if (!Uri.TryCreate(pds, UriKind.Absolute, out var server) || server.Scheme != Uri.UriSchemeHttps ||
				!string.IsNullOrEmpty(server.UserInfo) || server.AbsolutePath != "/" ||
				!string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment))
			{
				throw new ArgumentException("The AT Protocol server must be an HTTPS origin without a path, query, or credentials.", nameof(pds));
			}
			ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
			ArgumentException.ThrowIfNullOrWhiteSpace(appPassword);

			using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(server, "/xrpc/com.atproto.server.createSession"))
			{
				Content = JsonContent.Create(new { identifier, password = appPassword })
			};
			using var response = await client.SendAsync(request, cancellationToken);
			await EnsureSuccessAsync(response, "create session", cancellationToken);
			using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
			var did = GetRequiredString(body.RootElement, "did");
			var token = GetRequiredString(body.RootElement, "accessJwt");
			if (!MetaTags.IsValidAtprotoDid(did))
			{
				throw new JsonException("The AT Protocol server returned an invalid account DID.");
			}
			return new AtProtoSession(server, did, token);
		}

		public Task<AtProtoRecordReference> PutRecordAsync(AtProtoSession session, string collection, string recordKey, object record, CancellationToken cancellationToken, string swapRecord = null)
		{
			return WriteRecordAsync(session, collection, recordKey, record, false, swapRecord, cancellationToken);
		}

		public Task<AtProtoRecordReference> CreateRecordAsync(AtProtoSession session, string collection, string recordKey, object record, CancellationToken cancellationToken)
		{
			return WriteRecordAsync(session, collection, recordKey, record, true, null, cancellationToken);
		}

		public async Task<AtProtoRemoteRecord> GetRecordAsync(AtProtoSession session, string collection, string recordKey, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(session);
			var query = "?repo=" + Uri.EscapeDataString(session.Did) + "&collection=" + Uri.EscapeDataString(collection) + "&rkey=" + Uri.EscapeDataString(recordKey);
			using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(session.Server, "/xrpc/com.atproto.repo.getRecord" + query));
			if (session.Agent == null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
			using var response = await SendAsync(session, request, cancellationToken);
			if (!response.IsSuccessStatusCode)
			{
				var error = await ReadErrorCodeAsync(response, cancellationToken);
				if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound && error == "RecordNotFound")
				{
					return null;
				}
				throw new AtprotoRequestException(RecordOperation("read", collection), response.StatusCode, error);
			}
			using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
			var uri = GetRequiredString(body.RootElement, "uri");
			var cid = GetRequiredString(body.RootElement, "cid");
			if (uri != $"at://{session.Did}/{collection}/{recordKey}" || !body.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object)
			{
				throw new JsonException("The AT Protocol server returned an unexpected record.");
			}
			return new AtProtoRemoteRecord(uri, cid, JsonNode.Parse(value.GetRawText()).AsObject());
		}

		public Task<IReadOnlySet<string>> GetBlockedDidsAsync(AtProtoSession session, CancellationToken cancellationToken) =>
			GetAccountFilterDidsAsync(session, "app.bsky.graph.getBlocks", "blocks", AtProtoConnection.BlockListScope, "block list", cancellationToken);

		public Task<IReadOnlySet<string>> GetMutedDidsAsync(AtProtoSession session, CancellationToken cancellationToken) =>
			GetAccountFilterDidsAsync(session, "app.bsky.graph.getMutes", "mutes", AtProtoConnection.MuteListScope, "mute list", cancellationToken);

		private async Task<IReadOnlySet<string>> GetAccountFilterDidsAsync(AtProtoSession session, string method, string responseProperty, string requiredScope, string listName, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(session);
			var requestedScope = (session.Agent?.Credentials as idunno.AtProto.Authentication.DPoPAccessCredentials)?.RequestedScope;
			if (string.IsNullOrWhiteSpace(requestedScope) ||
				!requestedScope.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(requiredScope, StringComparer.Ordinal))
			{
				throw new AtProtoOAuthPermissionException();
			}

			const int pageSize = 100;
			const int maximumPages = 500;
			const int maximumDids = 50000;
			var dids = new HashSet<string>(StringComparer.Ordinal);
			var seenCursors = new HashSet<string>(StringComparer.Ordinal);
			string cursor = null;

			for (var page = 0; page < maximumPages; page++)
			{
				var endpoint = "/xrpc/" + method + "?limit=" + pageSize;
				if (!string.IsNullOrEmpty(cursor))
				{
					endpoint += "&cursor=" + Uri.EscapeDataString(cursor);
				}

				using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(session.Server, endpoint));
				using var response = await SendAsync(session, request, cancellationToken, "did:web:api.bsky.app#bsky_appview");
				if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
				{
					throw new AtProtoOAuthPermissionException();
				}
				await EnsureSuccessAsync(response, "read account filters", cancellationToken);
				using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
				if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty(responseProperty, out var accounts) || accounts.ValueKind != JsonValueKind.Array)
				{
					throw new JsonException("The Bluesky " + listName + " response is invalid.");
				}

				foreach (var account in accounts.EnumerateArray())
				{
					var did = GetRequiredString(account, "did");
					if (!MetaTags.IsValidAtprotoDid(did))
					{
						throw new JsonException("The Bluesky " + listName + " response contains an invalid DID.");
					}
					dids.Add(did);
					if (dids.Count > maximumDids)
					{
						throw new InvalidOperationException("The Bluesky " + listName + " exceeds the supported safety limit.");
					}
				}

				cursor = body.RootElement.TryGetProperty("cursor", out var cursorValue) && cursorValue.ValueKind == JsonValueKind.String
					? cursorValue.GetString() : null;
				if (string.IsNullOrEmpty(cursor))
				{
					return dids;
				}
				if (!seenCursors.Add(cursor) || page == maximumPages - 1)
				{
					throw new InvalidOperationException("The Bluesky " + listName + " pagination did not complete safely.");
				}
			}

			throw new InvalidOperationException("The Bluesky " + listName + " exceeds the supported pagination limit.");
		}

		private async Task<AtProtoRecordReference> WriteRecordAsync(AtProtoSession session, string collection, string recordKey, object record, bool create, string swapRecord, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(session);
			var payload = new JsonObject
			{
				["repo"] = session.Did,
				["collection"] = collection,
				["rkey"] = recordKey,
				["record"] = JsonSerializer.SerializeToNode(record),
				["validate"] = !collection.StartsWith("site.standard.", StringComparison.Ordinal)
			};
			if (swapRecord != null)
			{
				payload["swapRecord"] = swapRecord;
			}
			using var request = CreateRequest(session, create ? "com.atproto.repo.createRecord" : "com.atproto.repo.putRecord");
			request.Content = JsonContent.Create(payload);
			using var response = await SendAsync(session, request, cancellationToken);
			await EnsureSuccessAsync(response, RecordOperation(create ? "create" : "update", collection), cancellationToken);
			using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
			var uri = GetRequiredString(body.RootElement, "uri");
			var cid = GetRequiredString(body.RootElement, "cid");
			if (!string.Equals(uri, $"at://{session.Did}/{collection}/{recordKey}", StringComparison.Ordinal))
			{
				throw new JsonException("The AT Protocol server returned an unexpected record URI.");
			}
			return new AtProtoRecordReference(uri, cid);
		}

		public async Task<JsonObject> UploadImageAsync(AtProtoSession session, AtProtoImage image, CancellationToken cancellationToken)
		{
			ArgumentNullException.ThrowIfNull(session);
			ArgumentNullException.ThrowIfNull(image);
			using var request = CreateRequest(session, "com.atproto.repo.uploadBlob");
			request.Content = new ByteArrayContent(image.Bytes);
			request.Content.Headers.ContentType = new MediaTypeHeaderValue(image.ContentType);
			using var response = await SendAsync(session, request, cancellationToken);
			await EnsureSuccessAsync(response, "upload image", cancellationToken);
			using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
			if (!body.RootElement.TryGetProperty("blob", out var blob) || blob.ValueKind != JsonValueKind.Object ||
				GetRequiredString(blob, "$type") != "blob" || GetRequiredString(blob, "mimeType") != image.ContentType ||
				!blob.TryGetProperty("size", out var size) || !size.TryGetInt64(out var length) || length != image.Bytes.Length ||
				!blob.TryGetProperty("ref", out var reference) || string.IsNullOrWhiteSpace(GetRequiredString(reference, "$link")))
			{
				throw new JsonException("The AT Protocol server returned an invalid image blob.");
			}
			return JsonNode.Parse(blob.GetRawText()).AsObject();
		}

		public async Task DeleteRecordAsync(AtProtoSession session, string collection, string recordKey, CancellationToken cancellationToken, string swapRecord = null)
		{
			ArgumentNullException.ThrowIfNull(session);
			using var request = CreateRequest(session, "com.atproto.repo.deleteRecord");
			var payload = new JsonObject { ["repo"] = session.Did, ["collection"] = collection, ["rkey"] = recordKey };
			if (swapRecord != null)
			{
				payload["swapRecord"] = swapRecord;
			}
			request.Content = JsonContent.Create(payload);
			using var response = await SendAsync(session, request, cancellationToken);
			await EnsureSuccessAsync(response, RecordOperation("delete", collection), cancellationToken);
		}

		private static string RecordOperation(string operation, string collection) => operation + " " + (collection switch
		{
			"app.bsky.feed.post" => "Bluesky post",
			"app.bsky.feed.generator" => "Bluesky feed",
			"site.standard.publication" => "Standard.site publication",
			"site.standard.document" => "Standard.site document",
			_ => "record"
		});

		private static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken cancellationToken)
		{
			if (!response.IsSuccessStatusCode)
			{
				throw new AtprotoRequestException(operation, response.StatusCode, await ReadErrorCodeAsync(response, cancellationToken));
			}
		}

		private static async Task<string> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
		{
			try
			{
				using var error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
				if (error.RootElement.ValueKind != JsonValueKind.Object || !error.RootElement.TryGetProperty("error", out var code) || code.ValueKind != JsonValueKind.String)
				{
					return null;
				}
				var value = code.GetString();
				return value is "RecordNotFound" or "RecordAlreadyExists" or "InvalidRequest" or "InvalidRecord" or "InvalidRecordKey" or
					"InvalidToken" or "ExpiredToken" or "AuthRequired" or "AuthenticationRequired" or "InsufficientScope" or
					"InvalidSwap" or "RateLimitExceeded" or "UpstreamFailure" or "InternalServerError" ? value : null;
			}
			catch (JsonException)
			{
				return null;
			}
		}

		private static HttpRequestMessage CreateRequest(AtProtoSession session, string method)
		{
			var request = new HttpRequestMessage(HttpMethod.Post, new Uri(session.Server, "/xrpc/" + method));
			if (session.Agent == null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
			return request;
		}

		private async Task<HttpResponseMessage> SendAsync(AtProtoSession session, HttpRequestMessage request, CancellationToken cancellationToken, string serviceProxy = null)
		{
			if (session.Agent == null) return await client.SendAsync(request, cancellationToken);

			var sdk = new AtProtoHttpClient<string>(serviceProxy: serviceProxy) { MaximumResponseSize = 2 * 1024 * 1024 };
			var endpoint = request.RequestUri.PathAndQuery;
			var body = request.Content == null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
			var contentType = request.Content?.Headers.ContentType?.MediaType;
			Task CredentialsUpdated(idunno.AtProto.Authentication.AtProtoCredential updated, CancellationToken token)
			{
				if (updated is idunno.AtProto.Authentication.AccessCredentials access && session.Agent.CredentialsUpdatedAsync is { } callback)
					return callback(new idunno.AtProto.Events.CredentialsUpdatedEventArgs(access.Did, access.Service, access), token);
				return Task.CompletedTask;
			}
			for (var attempt = 0; ; attempt++)
			{
				var credentials = session.Agent.Credentials ?? throw new InvalidOperationException("The Bluesky session has ended.");
				AtProtoHttpResult<string> result;
				if (request.Method == HttpMethod.Get)
				{
					result = await sdk.Get(session.Server, endpoint, credentials: credentials, httpClient: client, onCredentialsUpdated: CredentialsUpdated, cancellationToken: cancellationToken);
				}
				else if (contentType != "application/json")
				{
					result = await sdk.PostBlob(session.Server, endpoint, body, requestHeaders: null,
						contentHeaders: [new NameValueHeaderValue("Content-Type", contentType)], credentials: credentials, httpClient: client, onCredentialsUpdated: CredentialsUpdated, cancellationToken: cancellationToken);
				}
				else
				{
					result = await sdk.Post(session.Server, endpoint, JsonNode.Parse(body), requestHeaders: null,
						credentials: credentials, httpClient: client, onCredentialsUpdated: CredentialsUpdated, cancellationToken: cancellationToken);
				}
				if (result.StatusCode == HttpStatusCode.Unauthorized && attempt == 0 &&
					(!ReferenceEquals(credentials, session.Agent.Credentials) || await session.Agent.RefreshCredentials(cancellationToken))) continue;
				var responseBody = result.Succeeded ? result.Result : JsonSerializer.Serialize(new { error = result.AtErrorDetail?.Error, message = result.AtErrorDetail?.Message });
				return new HttpResponseMessage(result.StatusCode) { Content = new StringContent(responseBody ?? string.Empty, System.Text.Encoding.UTF8, "application/json") };
			}
		}

		private static string GetRequiredString(JsonElement element, string propertyName)
		{
			if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var value) ||
				value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
			{
				throw new JsonException($"The AT Protocol server response is missing {propertyName}.");
			}
			return value.GetString();
		}
	}

	public sealed class AtProtoSession
	{
		internal AtProtoSession(Uri server, string did, string accessToken)
		{
			Server = server;
			Did = did;
			AccessToken = accessToken;
		}

		internal AtProtoSession(AtProtoAgent agent)
		{
			Agent = agent ?? throw new ArgumentNullException(nameof(agent));
			Server = agent.Credentials?.Service ?? throw new InvalidOperationException("The Bluesky session has no credentials.");
			Did = agent.Did?.ToString() ?? throw new InvalidOperationException("The Bluesky session has no account DID.");
		}

		internal Uri Server { get; }
		internal string AccessToken { get; }
		internal AtProtoAgent Agent { get; }
		public string Did { get; }
	}

	public sealed class AtProtoOAuthPermissionException : InvalidOperationException
	{
		public AtProtoOAuthPermissionException() : base("Reconnect Bluesky to grant DasBlog permission to check the connected account's block and mute lists.")
		{
		}
	}

	public sealed record AtProtoRecordReference(string Uri, string Cid);
	public sealed record AtProtoRemoteRecord(string Uri, string Cid, JsonObject Value);
}
