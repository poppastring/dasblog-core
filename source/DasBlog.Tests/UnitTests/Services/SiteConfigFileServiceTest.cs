using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Serialization;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.FileManagement;
using DasBlog.Services.FileManagement.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class SiteConfigFileServiceTest : IDisposable
	{
		private readonly string tempDirectory;
		private readonly string siteConfigPath;
		private readonly SiteConfigFileService service;

		public SiteConfigFileServiceTest()
		{
			tempDirectory = Path.Combine(Path.GetTempPath(), "dasblog-test-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(tempDirectory);
			siteConfigPath = Path.Combine(tempDirectory, "site.config");
			service = new SiteConfigFileService(
				Options.Create(new ConfigFilePathsDataOption { SiteConfigFilePath = siteConfigPath }),
				NullLogger<SiteConfigFileService>.Instance,
				new AtomicFileWriter());
		}

		[Fact]
		public void DeserializeConfig_MissingMailProviderDefaultsToCustom()
		{
			var serializer = new XmlSerializer(typeof(SiteConfig));
			using var reader = new StringReader("<SiteConfig />");

			var config = Assert.IsType<SiteConfig>(serializer.Deserialize(reader));

			Assert.Equal(MailProviderType.Custom, config.MailProvider);
		}

		[Fact]
		public void Configuration_FeatureSwitchesPersistOnlyInSiteXml()
		{
			var site = new SiteConfig { EnableBlueskyFeed = true, EnableStandardSitePublication = true };
			var meta = new MetaTags { BlueskyFeedUri = "at://example/feed", StandardSitePublicationUri = "at://example/publication" };
			using var siteWriter = new StringWriter();
			using var metaWriter = new StringWriter();
			new XmlSerializer(typeof(SiteConfig)).Serialize(siteWriter, site);
			new XmlSerializer(typeof(MetaTags)).Serialize(metaWriter, meta);
			var siteXml = XDocument.Parse(siteWriter.ToString());
			var metaXml = XDocument.Parse(metaWriter.ToString());

			Assert.Equal("true", siteXml.Root.Element("EnableBlueskyFeed").Value);
			Assert.Equal("true", siteXml.Root.Element("EnableStandardSitePublication").Value);
			Assert.Null(metaXml.Root.Element("EnableBlueskyFeed"));
			Assert.Null(metaXml.Root.Element("EnableStandardSitePublication"));
			Assert.Equal(meta.BlueskyFeedUri, metaXml.Root.Element("BlueskyFeedUri").Value);
			Assert.Equal(meta.StandardSitePublicationUri, metaXml.Root.Element("StandardSitePublicationUri").Value);
			using var reader = new StringReader(siteWriter.ToString());
			var reloaded = Assert.IsType<SiteConfig>(new XmlSerializer(typeof(SiteConfig)).Deserialize(reader));
			Assert.True(reloaded.EnableBlueskyFeed);
			Assert.True(reloaded.EnableStandardSitePublication);
		}

		[Fact]
		public async Task SaveConfig_DoesNotExposePartialXmlToConcurrentReaders()
		{
			service.SaveConfig(new SiteConfig { Theme = "dasblog", Description = "Initial configuration" });
			var largeDescription = new string('x', 8 * 1024 * 1024);
			var observedInvalidXml = false;

			for (var attempt = 0; attempt < 5 && !observedInvalidXml; attempt++)
			{
				var saveTask = Task.Run(() => service.SaveConfig(new SiteConfig
				{
					Theme = attempt % 2 == 0 ? "darkly" : "dasblog",
					Description = largeDescription
				}));

				while (!saveTask.IsCompleted)
				{
					try
					{
						using var stream = new FileStream(siteConfigPath, FileMode.Open, FileAccess.Read,
							FileShare.ReadWrite | FileShare.Delete);
						XDocument.Load(stream);
					}
					catch (XmlException)
					{
						observedInvalidXml = true;
					}
					catch (IOException)
					{
						// Retry while the writer is replacing or updating the file.
					}
				}

				await saveTask;
			}

			Assert.False(observedInvalidXml, "A concurrent reader observed a truncated or partially written site.config file.");
		}

		public void Dispose()
		{
			Directory.Delete(tempDirectory, recursive: true);
		}
	}
}
