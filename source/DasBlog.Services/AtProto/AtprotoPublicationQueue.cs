using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DasBlog.Services.AtProto.Interfaces;
using DasBlog.Services.FileManagement;
using DasBlog.Services.FileManagement.Interfaces;
using Microsoft.Extensions.Logging;

namespace DasBlog.Services.AtProto
{
	public sealed record AtprotoPublicationJob(string EntryId, bool Deleted, Guid Version, int Attempts, DateTimeOffset DueUtc);

	public sealed class AtprotoPublicationQueue : IAtprotoPublicationQueue
	{
		private readonly object gate = new();
		private readonly HashSet<string> reportedUnreadable = new();
		private readonly ILogger<AtprotoPublicationQueue> logger;
		private readonly IAtomicFileWriter writer;
		private readonly string folder;

		public AtprotoPublicationQueue(IDasBlogPathResolver paths, IAtomicFileWriter writer, ILogger<AtprotoPublicationQueue> logger)
		{
			this.logger = logger;
			this.writer = writer;
			folder = Path.Combine(paths.ContentFolderPath, ".atproto-publication-queue");
		}

		public void Enqueue(string entryId, bool deleted)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(entryId);
			lock (gate)
			{
				Write(new AtprotoPublicationJob(entryId, deleted, Guid.NewGuid(), 0, DateTimeOffset.UtcNow));
			}
		}

		public IReadOnlyList<AtprotoPublicationJob> GetDue()
		{
			lock (gate)
			{
				if (!Directory.Exists(folder))
				{
					reportedUnreadable.Clear();
					return Array.Empty<AtprotoPublicationJob>();
				}
				reportedUnreadable.RemoveWhere(file => !File.Exists(file));
				var jobs = new List<AtprotoPublicationJob>();
				foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
				{
					try
					{
						var job = JsonSerializer.Deserialize<AtprotoPublicationJob>(File.ReadAllText(file));
						if (job == null || string.IsNullOrWhiteSpace(job.EntryId) || PathFor(job.EntryId) != file)
							throw new InvalidDataException("Invalid publication job.");
						reportedUnreadable.Remove(file);
						if (job.DueUtc <= DateTimeOffset.UtcNow) jobs.Add(job);
					}
					catch (Exception ex)
					{
						if (reportedUnreadable.Add(file))
							AtprotoDiagnostics.LogFailure(logger, "Cannot read an AT Protocol publication job; it was retained", ex);
					}
				}
				return jobs.OrderBy(j => j.DueUtc).ToArray();
			}
		}

		public bool IsDue(AtprotoPublicationJob job)
		{
			lock (gate)
			{
				var current = Read(job.EntryId);
				return current?.Version == job.Version && current.DueUtc <= DateTimeOffset.UtcNow;
			}
		}

		public void Complete(AtprotoPublicationJob job)
		{
			lock (gate)
			{
				if (IsCurrent(job)) File.Delete(PathFor(job.EntryId));
			}
		}

		public void Retry(AtprotoPublicationJob job)
		{
			lock (gate)
			{
				var current = Read(job.EntryId);
				if (current?.Version != job.Version) return;
				var attempts = Math.Min(current.Attempts + 1, 16);
				var delay = TimeSpan.FromSeconds(Math.Min(3600, 5 * Math.Pow(2, Math.Min(attempts - 1, 10))));
				Write(current with { Attempts = attempts, DueUtc = DateTimeOffset.UtcNow.Add(delay) });
			}
		}

		private bool IsCurrent(AtprotoPublicationJob job) => Read(job.EntryId)?.Version == job.Version;

		private AtprotoPublicationJob Read(string entryId)
		{
			var path = PathFor(entryId);
			if (!File.Exists(path)) return null;
			var job = JsonSerializer.Deserialize<AtprotoPublicationJob>(File.ReadAllText(path));
			if (job == null || !string.Equals(job.EntryId, entryId, StringComparison.Ordinal))
				throw new InvalidDataException("Invalid publication job.");
			return job;
		}

		private string PathFor(string entryId) => Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entryId))) + ".json");

		private void Write(AtprotoPublicationJob job)
		{
			Directory.CreateDirectory(folder);
			var path = PathFor(job.EntryId);
			writer.Write(path, stream => JsonSerializer.Serialize(stream, job));
		}
	}
}
