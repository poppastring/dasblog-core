using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;

namespace DasBlog.Web.Services
{
	public interface IAtProtoReplyFilterProvider
	{
		Task<AtProtoReplyFilter> GetReplyFilterAsync(CancellationToken cancellationToken);
	}

	public sealed class AtProtoReplyFilterProvider : IAtProtoReplyFilterProvider
	{
		private static readonly SemaphoreSlim RefreshGate = new(1, 1);
		private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
		private readonly IAtProtoConnection connection;
		private readonly AtProtoRepositoryClient repository;
		private readonly IMemoryCache cache;

		public AtProtoReplyFilterProvider(IAtProtoConnection connection, AtProtoRepositoryClient repository, IMemoryCache cache)
		{
			this.connection = connection;
			this.repository = repository;
			this.cache = cache;
		}

		public async Task<AtProtoReplyFilter> GetReplyFilterAsync(CancellationToken cancellationToken)
		{
			var session = await connection.ConnectAsync(cancellationToken);
			var cacheKey = "atproto-reply-filter:" + session.Did;
			if (cache.TryGetValue(cacheKey, out AtProtoReplyFilter cached))
			{
				return cached;
			}

			await RefreshGate.WaitAsync(cancellationToken);
			try
			{
				if (cache.TryGetValue(cacheKey, out cached))
				{
					return cached;
				}

				var blockedDids = await repository.GetBlockedDidsAsync(session, cancellationToken);
				var mutedDids = await repository.GetMutedDidsAsync(session, cancellationToken);
				var filteredDids = new HashSet<string>(blockedDids, StringComparer.Ordinal);
				filteredDids.UnionWith(mutedDids);
				var replyFilter = new AtProtoReplyFilter(session.Did, filteredDids, Guid.NewGuid());
				cache.Set(cacheKey, replyFilter, CacheDuration);
				return replyFilter;
			}
			finally
			{
				RefreshGate.Release();
			}
		}
	}

	public sealed record AtProtoReplyFilter(string AccountDid, IReadOnlySet<string> FilteredDids, Guid CacheVersion = default);
}
