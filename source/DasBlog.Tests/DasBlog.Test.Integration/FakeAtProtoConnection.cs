using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Web.Services;
using DasBlog.Web.Services.Interfaces;

namespace DasBlog.Test.Integration
{
	internal sealed class FakeAtProtoConnection : IAtProtoConnection
	{
		private readonly AtProtoRepositoryClient repository;

		public FakeAtProtoConnection(AtProtoRepositoryClient repository) => this.repository = repository;

		public Task<AtProtoSession> ConnectAsync(CancellationToken cancellationToken) =>
			repository.CreateSessionAsync("https://pds.example", "alice.bsky.social", "test-password", cancellationToken);
	}

	internal sealed class FakeAtProtoReplyFilterProvider : IAtProtoReplyFilterProvider
	{
		public Exception Failure { get; set; }

		public Task<AtProtoReplyFilter> GetReplyFilterAsync(CancellationToken cancellationToken) => Failure == null
			? Task.FromResult(new AtProtoReplyFilter("did:plc:abc", new HashSet<string>()))
			: Task.FromException<AtProtoReplyFilter>(Failure);
	}
}
