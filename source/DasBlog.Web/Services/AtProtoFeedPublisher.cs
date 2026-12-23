using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Services.Interfaces;

namespace DasBlog.Web.Services
{
	public enum AtProtoFeedStatus
	{
		NotFound,
		Published,
		OtherService
	}

	public sealed class AtProtoFeedPublisher
	{
		private readonly IDasBlogSettings settings;
		private readonly IAtProtoConnection connection;
		private readonly AtProtoRepositoryClient repository;

		public AtProtoFeedPublisher(IDasBlogSettings settings, IAtProtoConnection connection, AtProtoRepositoryClient repository)
		{
			this.settings = settings;
			this.connection = connection;
			this.repository = repository;
		}

		public async Task<string> PublishAsync(CancellationToken cancellationToken)
		{
			var meta = settings.MetaTags;
			var uri = meta.BlueskyFeedUri?.Trim();
			var did = meta.BlueskyFeedServiceDid?.Trim();
			var name = AtProtoFeedDefaults.GetFeedName(settings.SiteConfiguration.Title);
			var description = AtProtoFeedDefaults.GetFeedDescription(settings.SiteConfiguration.Description);
			if (!settings.SiteConfiguration.EnableBlueskyFeed || !MetaTags.IsValidBlueskyFeedUri(uri) ||
				!MetaTags.TryGetBlueskyFeedEndpoint(did, out _) || string.IsNullOrWhiteSpace(name))
			{
				throw new InvalidOperationException("Save valid feed settings and connect a Bluesky account before publishing its declaration.");
			}

			var parts = uri.Substring(5).Split('/');
			var session = await connection.ConnectAsync(cancellationToken);
			if (!string.Equals(parts[0], session.Did, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("The feed URI must belong to the connected account.");
			}

			const string collection = "app.bsky.feed.generator";
			var existing = await repository.GetRecordAsync(session, collection, parts[2], cancellationToken);
			JsonObject record;
			if (existing == null)
			{
				record = new JsonObject { ["$type"] = collection, ["createdAt"] = DateTime.UtcNow.ToString("O") };
			}
			else
			{
				if (existing.Value["$type"]?.GetValue<string>() != collection || existing.Value["did"]?.GetValue<string>() != did)
				{
					throw new InvalidOperationException("The feed record already points to a different service; it was not changed.");
				}
				record = existing.Value.DeepClone().AsObject();
			}
			record["did"] = did;
			record["displayName"] = name;
			if (string.IsNullOrWhiteSpace(description)) record.Remove("description");
			else record["description"] = description;

			var result = existing == null
				? await repository.CreateRecordAsync(session, collection, parts[2], record, cancellationToken)
				: await repository.PutRecordAsync(session, collection, parts[2], record, cancellationToken, existing.Cid);
			return result.Uri;
		}

		public async Task<AtProtoFeedStatus> GetStatusAsync(CancellationToken cancellationToken)
		{
			var (_, _, did, record) = await GetConfiguredRecordAsync(cancellationToken);
			if (record == null) return AtProtoFeedStatus.NotFound;
			return IsMatchingFeed(record, did) ? AtProtoFeedStatus.Published : AtProtoFeedStatus.OtherService;
		}

		public async Task<bool> DeleteAsync(CancellationToken cancellationToken)
		{
			var (session, key, did, record) = await GetConfiguredRecordAsync(cancellationToken);
			if (record == null) return false;
			if (!IsMatchingFeed(record, did))
			{
				throw new InvalidOperationException("The feed record points to a different service; it was not deleted.");
			}

			await repository.DeleteRecordAsync(session, "app.bsky.feed.generator", key, cancellationToken, record.Cid);
			return true;
		}

		private async Task<(AtProtoSession Session, string Key, string Did, AtProtoRemoteRecord Record)> GetConfiguredRecordAsync(CancellationToken cancellationToken)
		{
			var uri = settings.MetaTags.BlueskyFeedUri?.Trim();
			var did = settings.MetaTags.BlueskyFeedServiceDid?.Trim();
			if (!MetaTags.IsValidBlueskyFeedUri(uri) || !MetaTags.TryGetBlueskyFeedEndpoint(did, out _))
			{
				throw new InvalidOperationException("Save valid feed settings before checking its declaration.");
			}

			var parts = uri.Substring(5).Split('/');
			var session = await connection.ConnectAsync(cancellationToken);
			if (!string.Equals(parts[0], session.Did, StringComparison.Ordinal))
			{
				throw new InvalidOperationException("The feed URI must belong to the connected account.");
			}

			var record = await repository.GetRecordAsync(session, "app.bsky.feed.generator", parts[2], cancellationToken);
			return (session, parts[2], did, record);
		}

		private static bool IsMatchingFeed(AtProtoRemoteRecord record, string did) =>
			record.Value["$type"]?.GetValue<string>() == "app.bsky.feed.generator" && record.Value["did"]?.GetValue<string>() == did;
	}
}
