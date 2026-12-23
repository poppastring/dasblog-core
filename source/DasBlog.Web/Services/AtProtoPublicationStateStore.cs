using System;
using System.IO;
using System.Text.Json;
using DasBlog.Services.FileManagement;
using DasBlog.Services.FileManagement.Interfaces;

namespace DasBlog.Web.Services
{
	public sealed class AtProtoPublicationStateStore
	{
		private readonly string directory;
		private readonly IAtomicFileWriter writer;

		public AtProtoPublicationStateStore(IDasBlogPathResolver paths, IAtomicFileWriter writer)
		{
			directory = Path.Combine(paths.ContentFolderPath, ".atproto", "published");
			this.writer = writer;
		}

		public AtProtoPublicationState Load(string entryId)
		{
			var path = GetPath(entryId);
			if (!File.Exists(path))
			{
				return null;
			}
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			var state = JsonSerializer.Deserialize<AtProtoPublicationState>(stream);
			if (state == null || state.Version != 1 || string.IsNullOrWhiteSpace(state.AccountDid) ||
				string.IsNullOrWhiteSpace(state.SiteUrl) || string.IsNullOrWhiteSpace(state.AnnouncementKey) ||
				string.IsNullOrWhiteSpace(state.DocumentKey))
			{
				throw new InvalidDataException("The AT Protocol publication state is invalid.");
			}
			return state;
		}

		public void Save(string entryId, AtProtoPublicationState state)
		{
			ArgumentNullException.ThrowIfNull(state);
			var path = GetPath(entryId);
			Directory.CreateDirectory(directory);
			writer.Write(path, stream => JsonSerializer.Serialize(stream, state));
		}

		private string GetPath(string entryId)
		{
			if (!Guid.TryParse(entryId, out var guid))
			{
				throw new ArgumentException("The post identifier must be a GUID.", nameof(entryId));
			}
			return Path.Combine(directory, guid.ToString("N") + ".json");
		}
	}

	public sealed class AtProtoPublicationState
	{
		public int Version { get; set; } = 1;
		public string AccountDid { get; set; }
		public string SiteUrl { get; set; }
		public string AnnouncementKey { get; set; }
		public DateTime AnnouncementCreatedUtc { get; set; }
		public string DocumentKey { get; set; }
		public bool AnnouncementAttempted { get; set; }
		public bool DocumentAttempted { get; set; }
		public string AnnouncementCid { get; set; }
	}
}
