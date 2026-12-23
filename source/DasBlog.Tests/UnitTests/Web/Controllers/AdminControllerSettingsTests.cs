using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Controllers;
using DasBlog.Web.Mappers;
using DasBlog.Web.Models.AdminViewModels;
using DasBlog.Web.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Web.Controllers
{
	public class AdminControllerSettingsTests
	{
		[Fact]
		[Trait("Category", "UnitTest")]
		public async Task Settings_Post_BlogFeaturesEnabled_PersistsCommentsDisabled()
		{
			var savedSiteConfig = await SaveSettings(enableBlogFeatures: true, enableComments: false);

			Assert.True(savedSiteConfig.EnableBlogFeatures);
			Assert.False(savedSiteConfig.EnableComments);
		}

		[Fact]
		[Trait("Category", "UnitTest")]
		public async Task Settings_Post_BlogFeaturesDisabled_PersistsCommentsDisabled()
		{
			var savedSiteConfig = await SaveSettings(enableBlogFeatures: false, enableComments: true);

			Assert.False(savedSiteConfig.EnableBlogFeatures);
			Assert.False(savedSiteConfig.EnableComments);
		}

		[Fact]
		public async Task Settings_Post_PreservesStandardSitePublicationState()
		{
			const string publicationUri = "at://did:plc:abc/site.standard.publication/3jzfcijpj2z2a";
			var existingMeta = new MetaTags { StandardSitePublicationUri = publicationUri };
			var controller = CreateController(new SiteConfig { EnableStandardSitePublication = true }, out var files, meta: existingMeta);
			var model = Assert.IsType<DasBlogSettingsViewModel>(Assert.IsType<ViewResult>(await controller.Settings()).Model);
			MetaTags persisted = null;
			files.Setup(manager => manager.SaveMetaConfig(It.IsAny<MetaTags>())).Callback<MetaTags>(value => persisted = value).Returns(true);

			await controller.Settings(model);

			files.Verify(manager => manager.SaveSiteConfig(It.Is<SiteConfig>(saved => saved.EnableStandardSitePublication)), Times.Once);
			Assert.NotNull(persisted);
			Assert.Equal(publicationUri, persisted.StandardSitePublicationUri);
		}

		[Fact]
		public async Task Settings_BlueskyFeed_PersistsConfiguration()
		{
			var controller = CreateController(new SiteConfig(), out var files);
			var model = Assert.IsType<DasBlogSettingsViewModel>(Assert.IsType<ViewResult>(await controller.Settings()).Model);
			model.SiteConfig.EnableBlueskyFeed = true;
			model.MetaConfig.BlueskyFeedUri = " at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/blog ";
			model.MetaConfig.BlueskyFeedServiceDid = " did:web:feeds.example.com ";
			SiteConfig persistedSite = null;
			MetaTags persistedMeta = null;
			files.Setup(manager => manager.SaveSiteConfig(It.IsAny<SiteConfig>())).Callback<SiteConfig>(value => persistedSite = value).Returns(true);
			files.Setup(manager => manager.SaveMetaConfig(It.IsAny<MetaTags>())).Callback<MetaTags>(value => persistedMeta = value).Returns(true);
			await controller.Settings(model);
			var reloaded = CreateController(persistedSite, out _, meta: persistedMeta);
			var loaded = Assert.IsType<DasBlogSettingsViewModel>(Assert.IsType<ViewResult>(await reloaded.Settings()).Model);
			Assert.True(loaded.SiteConfig.EnableBlueskyFeed);
			Assert.Equal("at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/blog", loaded.MetaConfig.BlueskyFeedUri);
			Assert.Equal("did:web:feeds.example.com", loaded.MetaConfig.BlueskyFeedServiceDid);
		}

		[Fact]
		public async Task Settings_AtprotoAccount_RoundTripsNonSecretValues()
		{
			var controller = CreateController(new SiteConfig { AtprotoAccountHandle = "old.bsky.social", AtprotoPdsOrigin = "https://old.example" }, out var files);
			var model = Assert.IsType<DasBlogSettingsViewModel>(Assert.IsType<ViewResult>(await controller.Settings()).Model);
			Assert.Equal("old.bsky.social", model.SiteConfig.AtprotoAccountHandle);
			Assert.Equal("https://old.example", model.SiteConfig.AtprotoPdsOrigin);
			model.SiteConfig.AtprotoAccountHandle = " new.bsky.social ";
			model.SiteConfig.AtprotoPdsOrigin = " https://pds.example ";
			SiteConfig persisted = null;
			files.Setup(manager => manager.SaveSiteConfig(It.IsAny<SiteConfig>()))
				.Callback<SiteConfig>(value => persisted = value)
				.Returns(true);
			await controller.Settings(model);
			Assert.Equal("new.bsky.social", persisted.AtprotoAccountHandle);
			Assert.Equal("https://pds.example", persisted.AtprotoPdsOrigin);

			var reloadedController = CreateController(persisted, out _);
			var reloadedModel = Assert.IsType<DasBlogSettingsViewModel>(Assert.IsType<ViewResult>(await reloadedController.Settings()).Model);
			Assert.Equal("new.bsky.social", reloadedModel.SiteConfig.AtprotoAccountHandle);
		}

		[Theory]
		[InlineData("https://pds.example", true)]
		[InlineData("https://pds.example:8443/", true)]
		[InlineData("http://pds.example", false)]
		[InlineData("https://user:password@pds.example", false)]
		[InlineData("https://pds.example/path", false)]
		[InlineData("https://pds.example/a/..", false)]
		[InlineData("https://pds.example?query=1", false)]
		public void Settings_AtprotoPdsOrigin_RequiresHttpsOrigin(string origin, bool valid)
		{
			var model = new SiteViewModel { AtprotoPdsOrigin = origin };
			var errors = model.Validate(new ValidationContext(model));
			Assert.Equal(valid, !System.Linq.Enumerable.Any(errors, e => System.Linq.Enumerable.Contains(e.MemberNames, nameof(model.AtprotoPdsOrigin))));
		}

		[Theory]
		[InlineData("name.bsky.social", true)]
		[InlineData("@name.bsky.social", false)]
		[InlineData("name.example-", false)]
		public void Settings_AtprotoAccountHandle_ValidatesDomainHandle(string handle, bool valid)
		{
			var model = new SiteViewModel { AtprotoAccountHandle = handle };
			var errors = model.Validate(new ValidationContext(model));
			Assert.Equal(valid, !System.Linq.Enumerable.Any(errors, e => System.Linq.Enumerable.Contains(e.MemberNames, nameof(model.AtprotoAccountHandle))));
		}
		[Theory]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public async Task Settings_HashtagLinks_RoundTripsAndClearsCachedFrontPageWhenChanged(bool existingValue, bool newValue)
		{
			var cache = new Mock<IMemoryCache>();
			var controller = CreateController(new SiteConfig { EnableRewritingHashtagsToCategoryLinks = existingValue }, out var files, cache.Object);
			var view = Assert.IsType<ViewResult>(await controller.Settings());
			var model = Assert.IsType<DasBlogSettingsViewModel>(view.Model);
			Assert.Equal(existingValue, model.SiteConfig.EnableRewritingHashtagsToCategoryLinks);

			model.SiteConfig.EnableRewritingHashtagsToCategoryLinks = newValue;
			await controller.Settings(model);

			files.Verify(manager => manager.SaveSiteConfig(It.Is<SiteConfig>(saved => saved.EnableRewritingHashtagsToCategoryLinks == newValue)), Times.Once);
			cache.Verify(value => value.Remove("CACHEKEY_FRONTPAGE"), existingValue == newValue ? Times.Never() : Times.Once());
		}

		[Theory]
		[InlineData("smtp.sendgrid.net")]
		[InlineData("smtp-relay.brevo.com")]
		[InlineData("smtp.example.com")]
		[Trait("Category", "UnitTest")]
		public async Task Settings_LegacyCustomSmtp_PreservesConfigurationWhenSaving(string server)
		{
			var existing = new SiteConfig
			{
				SmtpServer = server,
				SmtpPort = 2525,
				SmtpUserName = "legacy-user",
				SmtpPassword = "existing-password",
				EnableSmtpAuthentication = false,
				UseSSLForSMTP = false
			};
			var controller = CreateController(existing, out var fileSystemBinaryManager);
			var view = Assert.IsType<ViewResult>(await controller.Settings());
			var model = Assert.IsType<DasBlogSettingsViewModel>(view.Model);
			Assert.Equal(MailProviderType.Custom, model.SiteConfig.MailProvider);
			Assert.Empty(model.SiteConfig.Validate(new ValidationContext(model.SiteConfig)));

			model.SiteConfig.SmtpPassword = null;
			await controller.Settings(model);

			fileSystemBinaryManager.Verify(manager => manager.SaveSiteConfig(It.Is<SiteConfig>(saved =>
				saved.MailProvider == MailProviderType.Custom && saved.SmtpServer == server
				&& saved.SmtpPort == 2525 && saved.SmtpUserName == "legacy-user"
				&& saved.SmtpPassword == "existing-password" && !saved.EnableSmtpAuthentication
				&& !saved.UseSSLForSMTP)), Times.Once);
		}

		[Theory]
		[InlineData(MailProviderType.SendGrid, null, false)]
		[InlineData(MailProviderType.Brevo, null, false)]
		[InlineData(MailProviderType.SendGrid, "existing-password", true)]
		[InlineData(MailProviderType.Brevo, "existing-password", true)]
		[Trait("Category", "UnitTest")]
		public async Task Settings_PostSelectedProvider_ValidatesEffectivePassword(MailProviderType provider, string existingPassword, bool shouldSave)
		{
			var controller = CreateController(new SiteConfig { SmtpPassword = existingPassword }, out var fileSystemBinaryManager);
			var model = new DasBlogSettingsViewModel
			{
				MetaConfig = new MetaViewModel(),
				SiteConfig = new SiteViewModel { MailProvider = provider }
			};

			await controller.Settings(model);

			if (shouldSave)
			{
				fileSystemBinaryManager.Verify(manager => manager.SaveSiteConfig(It.Is<SiteConfig>(saved => saved.SmtpPassword == existingPassword)), Times.Once);
			}
			else
			{
				Assert.True(controller.ModelState.ContainsKey("SiteConfig.SmtpPassword"));
				fileSystemBinaryManager.Verify(manager => manager.SaveSiteConfig(It.IsAny<SiteConfig>()), Times.Never);
			}
		}

		private static async Task<SiteConfig> SaveSettings(bool enableBlogFeatures, bool enableComments)
		{
			var controller = CreateController(new SiteConfig(), out var fileSystemBinaryManager);
			SiteConfig savedSiteConfig = null;
			fileSystemBinaryManager.Setup(manager => manager.SaveSiteConfig(It.IsAny<SiteConfig>()))
				.Callback<SiteConfig>(config => savedSiteConfig = config).Returns(true);

			await controller.Settings(new DasBlogSettingsViewModel
			{
				MetaConfig = new MetaViewModel(),
				SiteConfig = new SiteViewModel
				{
					EnableBlogFeatures = enableBlogFeatures,
					EnableComments = enableComments
				}
			});

			return Assert.IsType<SiteConfig>(savedSiteConfig);
		}

		private static AdminController CreateController(SiteConfig existing, out Mock<IFileSystemBinaryManager> fileSystemBinaryManager, IMemoryCache cache = null, MetaTags meta = null)
		{
			var dasBlogSettings = new Mock<IDasBlogSettings>();
			dasBlogSettings.SetupGet(settings => settings.SiteConfiguration).Returns(existing);
			dasBlogSettings.SetupGet(settings => settings.MetaTags).Returns(meta ?? new MetaTags());

			fileSystemBinaryManager = new Mock<IFileSystemBinaryManager>();
			fileSystemBinaryManager.Setup(manager => manager.SaveSiteConfig(It.IsAny<SiteConfig>())).Returns(true);
			fileSystemBinaryManager.Setup(manager => manager.SaveMetaConfig(It.IsAny<MetaTags>())).Returns(true);

			var blogManager = new Mock<IBlogManager>();
			blogManager.Setup(manager => manager.GetAllEntries()).Returns(new EntryCollection());
			blogManager.Setup(manager => manager.GetCategories()).Returns(new CategoryCacheEntryCollection());

			var mapperConfiguration = new MapperConfiguration(
				configuration => configuration.AddProfile<ProfileSettings>(),
				NullLoggerFactory.Instance);
			var mastodonSettingsResolver = new Mock<IMastodonSettingsResolver>();
			var socialViewModelCreator = new Mock<IAdminSocialViewModelCreator>();
			socialViewModelCreator.Setup(creator => creator.PopulateAsync(It.IsAny<DasBlogSettingsViewModel>(), It.IsAny<CancellationToken>()))
				.Returns(Task.CompletedTask);
			var controller = new AdminController(
				dasBlogSettings.Object,
				mastodonSettingsResolver.Object,
				fileSystemBinaryManager.Object,
				mapperConfiguration.CreateMapper(),
				blogManager.Object,
				Mock.Of<ICommentManager>(),
				Mock.Of<IHostApplicationLifetime>(),
				Mock.Of<ILogger<AdminController>>(),
				cache ?? Mock.Of<IMemoryCache>(),
				Mock.Of<ISiteSecurityManager>(),
				socialViewModelCreator.Object);
			controller.TempData = new TempDataDictionary(new DefaultHttpContext(), Mock.Of<ITempDataProvider>());
			return controller;
		}
	}
}
