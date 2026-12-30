using System;
using System.IO;
using DasBlog.Services.FileManagement;
using DasBlog.Web.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DasBlog.Test.Integration
{
	public class AtProtoPublicationStateStoreTests
	{
		[Fact]
		public void Save_Reload_PreservesRecordIdentityAndRejectsInvalidId()
		{
			var directory = Path.Combine(Path.GetTempPath(), "dasblog-atproto-state-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(directory);
			try
			{
				var paths = new DasBlogPathResolver(directory, "Test", new ConfigurationBuilder().Build());
				var store = new AtProtoPublicationStateStore(paths, new AtomicFileWriter());
				const string entryId = "46fa37da-5bc5-4ec4-a989-6e5a8e6a1d0c";
				var state = new AtProtoPublicationState
				{
					AccountDid = "did:plc:abc",
					SiteUrl = "https://example.com/blog",
					AnnouncementKey = "3jzfcijpj2z2a",
					DocumentKey = "dasblog-abc",
					AnnouncementAttempted = true
				};

				store.Save(entryId, state);
				var reloaded = new AtProtoPublicationStateStore(paths, new AtomicFileWriter()).Load(entryId);

				Assert.Equal(state.AccountDid, reloaded.AccountDid);
				Assert.Equal(state.AnnouncementKey, reloaded.AnnouncementKey);
				Assert.True(reloaded.AnnouncementAttempted);
				Assert.False(reloaded.DocumentAttempted);
				Assert.Throws<ArgumentException>(() => store.Load("..\\outside"));
			}
			finally
			{
				Directory.Delete(directory, recursive: true);
			}
		}
	}
}
