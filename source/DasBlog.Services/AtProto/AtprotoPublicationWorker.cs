using System;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Services.AtProto.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DasBlog.Services.AtProto
{
	public sealed class AtprotoPublicationWorker : BackgroundService
	{
		private readonly AtprotoPublicationQueue queue;
		private readonly IServiceScopeFactory scopes;
		private readonly ILogger<AtprotoPublicationWorker> logger;

		public AtprotoPublicationWorker(AtprotoPublicationQueue queue, IServiceScopeFactory scopes, ILogger<AtprotoPublicationWorker> logger)
		{
			this.queue = queue;
			this.scopes = scopes;
			this.logger = logger;
		}

		protected override async Task ExecuteAsync(CancellationToken stoppingToken)
		{
			while (!stoppingToken.IsCancellationRequested)
			{
				try
				{
					foreach (var job in queue.GetDue())
					{
						using var scope = scopes.CreateScope();
						var processor = scope.ServiceProvider.GetService<IAtprotoPublicationProcessor>();
						if (processor == null)
						{
							logger.LogWarning("ATProto publication jobs are pending, but no processor is registered.");
							break;
						}
						try
						{
							if (!queue.IsDue(job)) continue;
							await processor.ProcessAsync(job.EntryId, job.Deleted, stoppingToken);
							queue.Complete(job);
							logger.LogInformation("ATProto publication job completed for entry {EntryId}.", job.EntryId);
						}
						catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
						catch (Exception ex)
						{
							logger.LogError(ex, "ATProto publication failed for entry {EntryId} on attempt {Attempt}; retrying.", job.EntryId, job.Attempts + 1);
							queue.Retry(job);
						}
					}
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
				catch (Exception ex) { logger.LogError(ex, "ATProto publication queue failed; retrying."); }
				try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
			}
		}
	}
}
