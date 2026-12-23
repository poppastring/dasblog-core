using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.AtProto;
using DasBlog.Services.AtProto.Interfaces;
using DasBlog.Services.FileManagement;
using DasBlog.Services.FileManagement.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DasBlog.Test.Integration
{
	public class AtprotoPublicationQueueTests
	{
		[Fact]
		public void Queue_Enqueue_CreatesPendingJob()
		{
			WithQueue((queue, root) =>
			{
				queue.Enqueue("post", false);
				Assert.True(Directory.Exists(Path.Combine(root, ".atproto-publication-queue")));
				Assert.False(Assert.Single(queue.GetDue()).Deleted);
			});
		}

		[Fact]
		public void Queue_ConcurrentUpdateAndRestart_RetainsNewestJobAndRetry()
		{
			WithQueue((queue, root) =>
			{
				queue.Enqueue("post", false);
				var old = Assert.Single(queue.GetDue());
				queue.Enqueue("post", true);
				Assert.False(queue.IsDue(old));
				queue.Complete(old);
				queue.Retry(old);
				var newest = Assert.Single(CreateQueue(root).GetDue());
				Assert.True(newest.Deleted);
				Assert.NotEqual(old.Version, newest.Version);
				queue.Retry(newest);
				var file = Assert.Single(Directory.GetFiles(Path.Combine(root, ".atproto-publication-queue"), "*.json"));
				var persisted = JsonSerializer.Deserialize<AtprotoPublicationJob>(File.ReadAllText(file));
				Assert.Equal(1, persisted.Attempts);
				Assert.True(persisted.DueUtc > DateTimeOffset.UtcNow);
				Assert.Empty(CreateQueue(root).GetDue());
				queue.Enqueue("post", false);
				var replacement = Assert.Single(CreateQueue(root).GetDue());
				Assert.False(replacement.Deleted);
				Assert.True(queue.IsDue(replacement));
				Assert.NotEqual(newest.Version, replacement.Version);
				queue.Complete(replacement);
				Assert.Empty(queue.GetDue());
			});
		}

		[Fact]
		public async Task Worker_UpdateWhileProcessing_PreservesDeleteJob()
		{
			var root = CreateRoot();
			try
			{
				var queue = CreateQueue(root);
				var processor = new BlockingProcessor();
				using var services = new ServiceCollection().AddSingleton<IAtprotoPublicationProcessor>(processor).BuildServiceProvider();
				using var worker = new AtprotoPublicationWorker(queue, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<AtprotoPublicationWorker>.Instance);
				queue.Enqueue("post", false);
				await worker.StartAsync(CancellationToken.None);
				await processor.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
				queue.Enqueue("post", true);
				processor.Release.TrySetResult();
				await processor.Returned.Task.WaitAsync(TimeSpan.FromSeconds(10));
				await worker.StopAsync(CancellationToken.None);
				var pending = Assert.Single(CreateQueue(root).GetDue());
				Assert.Equal("post", pending.EntryId);
				Assert.True(pending.Deleted);
			}
			finally { Directory.Delete(root, true); }
		}

		private static void WithQueue(Action<AtprotoPublicationQueue, string> action)
		{
			var root = CreateRoot();
			try { action(CreateQueue(root), root); }
			finally { Directory.Delete(root, true); }
		}

		private static string CreateRoot()
		{
			var directory = new DirectoryInfo(Directory.GetCurrentDirectory());
			while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "source"))) directory = directory.Parent;
			if (directory == null) throw new InvalidOperationException("Repository root not found.");
			var root = Path.Combine(directory.FullName, ".atproto-queue-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(root);
			return root;
		}

		private static AtprotoPublicationQueue CreateQueue(string root)
		{
			var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { ["ContentDir"] = root }).Build();
			return new AtprotoPublicationQueue(new DasBlogPathResolver(root, "Test", configuration), new AtomicFileWriter(), NullLogger<AtprotoPublicationQueue>.Instance);
		}

		private sealed class BlockingProcessor : IAtprotoPublicationProcessor
		{
			public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
			public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
			public TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
			public Task EnsureStandardSitePublicationAsync(DasBlog.Services.ConfigFile.SiteConfig siteConfig, DasBlog.Services.ConfigFile.MetaTags metaTags, CancellationToken cancellationToken) => Task.CompletedTask;

			public async Task ProcessAsync(string entryId, bool deleted, CancellationToken cancellationToken)
			{
				Assert.Equal("post", entryId);
				Assert.False(deleted);
				Started.TrySetResult();
				await Release.Task.WaitAsync(cancellationToken);
				Returned.TrySetResult();
			}
		}
	}
}
