using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services;
using idunno.AtProto;
using idunno.AtProto.Authentication;

namespace DasBlog.Web.Services
{
	public interface IAtProtoConnection
	{
		Task<AtProtoSession> ConnectAsync(CancellationToken cancellationToken);
	}

	public interface IAtProtoOAuthConnection
	{
		object Metadata();
		Task<(Uri StartUri, string Correlation)> BeginAsync(string handle, CancellationToken cancellationToken);
		Task<string> CompleteAsync(string state, string correlation, string callback, CancellationToken cancellationToken);
		Task DisconnectAsync(CancellationToken cancellationToken);
	}

	public sealed class AtProtoConnection : IAtProtoConnection, IAtProtoOAuthConnection, IDisposable
	{
		internal const string BlockListScope = "rpc:app.bsky.graph.getBlocks?aud=did:web:api.bsky.app%23bsky_appview";
		internal const string MuteListScope = "rpc:app.bsky.graph.getMutes?aud=did:web:api.bsky.app%23bsky_appview";
		private static readonly string[] Scopes = ["atproto", "repo:app.bsky.feed.post", "repo:app.bsky.feed.generator", "repo:site.standard.publication", "repo:site.standard.document", "blob:image/*", BlockListScope, MuteListScope];
		private readonly IDasBlogSettings settings;
		private readonly AtProtoOAuthStore store;
		private readonly SemaphoreSlim gate = new(1, 1);
		private readonly object sync = new();
		private readonly ConcurrentDictionary<string, PendingLogin> pending = new();
		private AtProtoAgent agent;
		private bool loaded;

		public AtProtoConnection(IDasBlogSettings settings, AtProtoOAuthStore store)
		{
			this.settings = settings;
			this.store = store;
		}

		private Uri SiteRoot
		{
			get
			{
				if (!Uri.TryCreate(settings.SiteConfiguration.Root?.TrimEnd('/') + "/", UriKind.Absolute, out var root) ||
					root.Scheme != Uri.UriSchemeHttps || !root.IsDefaultPort || !string.IsNullOrEmpty(root.UserInfo) ||
					!string.IsNullOrEmpty(root.Query) || !string.IsNullOrEmpty(root.Fragment))
				{
					throw new InvalidOperationException("Configure the public HTTPS site URL before connecting Bluesky.");
				}
				return root;
			}
		}

		private Uri MetadataUri => new(SiteRoot, "atproto/oauth/client-metadata.json");
		private Uri CallbackUri => new(SiteRoot, "admin/atproto/callback");

		public object Metadata()
		{
			var key = store.GetSigningKey();
			return new
			{
				client_id = MetadataUri.AbsoluteUri,
				client_name = "DasBlog",
				client_uri = SiteRoot.AbsoluteUri,
				application_type = "web",
				redirect_uris = new[] { CallbackUri.AbsoluteUri },
				grant_types = new[] { "authorization_code", "refresh_token" },
				response_types = new[] { "code" },
				scope = string.Join(" ", Scopes),
				token_endpoint_auth_method = "private_key_jwt",
				token_endpoint_auth_signing_alg = "ES256",
				dpop_bound_access_tokens = true,
				jwks = new { keys = new[] { JsonNode.Parse(key.ToPublicJwk()) } }
			};
		}

		private AtProtoAgent NewAgent()
		{
			return new AtProtoAgent(new AtProtoAgentOptions
			{
				EnableBackgroundTokenRefresh = false,
				OAuthOptions = new OAuthOptions
				{
					ClientId = MetadataUri.AbsoluteUri,
					ReturnUri = CallbackUri,
					Scopes = Scopes,
					ClientSigningKey = store.GetSigningKey()
				}
			});
		}

		public async Task<(Uri StartUri, string Correlation)> BeginAsync(string handle, CancellationToken cancellationToken)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(handle);
			using var temporary = NewAgent();
			var expectedDid = await temporary.ResolveHandle(handle.Trim(), cancellationToken)
				?? throw new InvalidOperationException("Could not resolve the Bluesky handle.");
			if (!await IdentityResolution.VerifyHandleAsync(new Handle(handle.Trim()), expectedDid, cancellationToken: cancellationToken))
				throw new InvalidOperationException("The Bluesky handle could not be verified against its account.");
			var expectedPds = await temporary.ResolvePds(expectedDid, cancellationToken)
				?? throw new InvalidOperationException("Could not resolve the account's personal data server.");
			var client = temporary.CreateOAuthClient();
			var start = await temporary.BuildOAuth2LoginUri(client, handle.Trim(), cancellationToken: cancellationToken);
			var state = client.State ?? throw new InvalidOperationException("Could not start Bluesky authorization.");
			if (!Uri.TryCreate(state.ExpectedService, UriKind.Absolute, out var discoveredPds) || discoveredPds != expectedPds)
				throw new InvalidOperationException("The account's personal data server changed during authorization. Try again.");
			var correlation = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
			foreach (var entry in pending.Where(entry => entry.Value.Expires < DateTimeOffset.UtcNow)) pending.TryRemove(entry.Key, out _);
			if (!pending.TryAdd(state.State, new PendingLogin(state, expectedDid, correlation, DateTimeOffset.UtcNow.AddMinutes(10))))
				throw new InvalidOperationException("Could not save Bluesky authorization state.");
			return (start, correlation);
		}

		public async Task<string> CompleteAsync(string state, string correlation, string callback, CancellationToken cancellationToken)
		{
			if (string.IsNullOrEmpty(state) || string.IsNullOrEmpty(correlation) || !pending.TryGetValue(state, out var login) ||
				login.Expires < DateTimeOffset.UtcNow || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(correlation), Encoding.UTF8.GetBytes(login.Correlation)) ||
				!pending.TryRemove(state, out login))
				throw new InvalidOperationException("The Bluesky authorization request expired or did not match this browser. Try connecting again.");

			await gate.WaitAsync(cancellationToken);
			try
			{
				var candidate = NewAgent();
				try
				{
					var client = candidate.CreateOAuthClient(login.State);
					if (!await candidate.ProcessOAuth2LoginResponse(client, callback, login.Did, cancellationToken) || candidate.Credentials is not DPoPAccessCredentials credentials)
						throw new InvalidOperationException("Bluesky authorization was not completed.");
					lock (sync)
					{
						store.Save(credentials);
						var previous = agent;
						agent = candidate;
						loaded = true;
						Attach(candidate);
						previous?.Dispose();
					}
					return credentials.Did.ToString();
				}
				catch
				{
					candidate.Dispose();
					throw;
				}
			}
			finally { gate.Release(); }
		}

		private void Attach(AtProtoAgent current)
		{
			current.CredentialsUpdatedAsync = (args, cancellationToken) =>
			{
				if (args.AccessCredentials is not DPoPAccessCredentials credentials)
					throw new InvalidOperationException("The Bluesky session has unexpected credentials.");
				lock (sync)
				{
					if (ReferenceEquals(agent, current) && ReferenceEquals(current.Credentials, credentials)) store.Save(credentials);
				}
				return Task.CompletedTask;
			};
		}

		private void Load()
		{
			if (loaded) return;
			var credentials = store.Load();
			if (credentials != null)
			{
				if (!string.Equals(credentials.OAuthClientId, MetadataUri.AbsoluteUri, StringComparison.Ordinal) ||
					!string.Equals(credentials.ClientSigningKeyId, store.GetSigningKey().KeyId, StringComparison.Ordinal))
					throw new InvalidOperationException("The saved Bluesky session belongs to a different site URL or signing key. Connect again.");
				agent = NewAgent();
				agent.Credentials = credentials;
				Attach(agent);
			}
			loaded = true;
		}

		public async Task<AtProtoSession> ConnectAsync(CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try
			{
				Load();
				if (agent != null)
				{
					if (agent.Credentials == null || (agent.Credentials.ExpiresOn <= DateTimeOffset.UtcNow.AddMinutes(1) && !await agent.RefreshCredentials(cancellationToken)))
						throw new InvalidOperationException("The Bluesky session expired. Connect the account again.");
					return new AtProtoSession(agent);
				}
				throw new InvalidOperationException("Connect your Bluesky account in Social settings before publishing.");
			}
			finally { gate.Release(); }
		}

		public async Task DisconnectAsync(CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try
			{
				try
				{
					Load();
					if (agent != null) await agent.Logout(cancellationToken);
				}
				finally
				{
					lock (sync)
					{
						store.Delete();
						agent?.Dispose();
						agent = null;
						loaded = true;
					}
				}
			}
			finally { gate.Release(); }
		}

		public void Dispose() => agent?.Dispose();

		private sealed record PendingLogin(OAuthLoginState State, Did Did, string Correlation, DateTimeOffset Expires);
	}
}
