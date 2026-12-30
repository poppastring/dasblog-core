using System;
using System.Collections.Generic;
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
			var queueFailureReported = false;
			var missingProcessorReported = false;
			var reportedFailures = new Dictionary<string, (Guid Version, string Failure)>();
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
							if (!missingProcessorReported)
							{
								AtprotoDiagnostics.LogFailure(logger, "AT Protocol publication jobs are pending; no processor is registered", new InvalidOperationException());
								missingProcessorReported = true;
							}
							break;
						}
						missingProcessorReported = false;
						try
						{
							if (!queue.IsDue(job)) continue;
							await processor.ProcessAsync(job.EntryId, job.Deleted, stoppingToken);
							queue.Complete(job);
							reportedFailures.Remove(job.EntryId);
							logger.LogInformation("ATProto publication job completed for entry {EntryId}.", job.EntryId);
						}
						catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
						catch (AtprotoPublicationScheduledException)
						{
							reportedFailures.Remove(job.EntryId);
							queue.Retry(job);
						}
						catch (Exception ex)
						{
							var entry = Guid.TryParse(job.EntryId, out var id) ? id.ToString() : "unknown";
							var failure = (job.Version, AtprotoDiagnostics.Describe(ex));
							if (!reportedFailures.TryGetValue(job.EntryId, out var previous) || previous != failure)
							{
								AtprotoDiagnostics.LogFailure(logger, $"AT Protocol publication failed for entry {entry}; retrying", ex);
								reportedFailures[job.EntryId] = failure;
							}
							queue.Retry(job);
						}
					}
					queueFailureReported = false;
				}
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
				catch (Exception ex)
				{
					if (!queueFailureReported)
					{
						AtprotoDiagnostics.LogFailure(logger, "AT Protocol publication queue failed; retrying", ex);
						queueFailureReported = true;
					}
				}
				try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
				catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
			}
		}
	}
}
