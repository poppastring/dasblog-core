using System;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services.AtProto.Interfaces;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Controllers;
using DasBlog.Web.Services.Interfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Moq;
using Xunit;

namespace DasBlog.Tests.UnitTests.Web.Controllers
{
	public class AtProtoOAuthControllerTests
	{
		private const string AccountDid = "did:plc:abcdefghijklmnopqrstuvwx";

		[Theory]
		[InlineData("", "/admin/atproto/callback")]
		[InlineData("/blog", "/blog/admin/atproto/callback")]
		[InlineData("/blog/", "/blog/admin/atproto/callback")]
		public async Task Connect_PathBase_CorrelationCookieMatchesCallbackAndIsDeleted(string pathBase, string expectedPath)
		{
			var connection = new Mock<IAtProtoOAuthConnection>();
			connection.Setup(value => value.BeginAsync("alice.example", It.IsAny<CancellationToken>()))
				.ReturnsAsync((new Uri("https://example.com/authorize"), "correlation"));
			connection.Setup(value => value.CompleteAsync("state", "correlation", It.IsAny<string>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(AccountDid);
			var files = new Mock<IFileSystemBinaryManager>();
			files.Setup(value => value.SaveSiteConfig(It.IsAny<SiteConfig>())).Returns(true);
			files.Setup(value => value.SaveMetaConfig(It.IsAny<MetaTags>())).Returns(true);
			var mapper = new Mock<IMapper>();
			mapper.Setup(value => value.Map<SiteConfig, SiteConfig>(It.IsAny<SiteConfig>())).Returns(new SiteConfig());
			var processor = new Mock<IAtprotoPublicationProcessor>();
			processor.Setup(value => value.EnsureStandardSitePublicationAsync(It.IsAny<SiteConfig>(), It.IsAny<MetaTags>(), It.IsAny<CancellationToken>()))
				.Returns(Task.CompletedTask);
			var controller = CreateController(connection.Object, files.Object, new MetaTags(), processor.Object, mapper.Object);
			controller.Request.PathBase = pathBase;

			Assert.IsType<RedirectResult>(await controller.Connect("alice.example", CancellationToken.None));
			var cookie = SetCookieHeaderValue.Parse(Assert.Single(controller.Response.Headers.SetCookie));
			Assert.Equal(expectedPath, cookie.Path.Value);
			Assert.True(cookie.Secure);
			Assert.True(cookie.HttpOnly);
			Assert.Equal(Microsoft.Net.Http.Headers.SameSiteMode.Lax, cookie.SameSite);

			controller.ControllerContext.HttpContext = new DefaultHttpContext();
			controller.Request.PathBase = pathBase;
			controller.Request.Headers.Cookie = cookie.Name.Value + "=" + cookie.Value.Value;
			Assert.IsType<RedirectToActionResult>(await controller.Callback("state", CancellationToken.None));
			connection.Verify(value => value.CompleteAsync("state", "correlation", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
			var deletedCookie = SetCookieHeaderValue.Parse(Assert.Single(controller.Response.Headers.SetCookie));
			Assert.Equal(cookie.Name, deletedCookie.Name);
			Assert.Equal(expectedPath, deletedCookie.Path.Value);
			Assert.True(deletedCookie.Expires < DateTimeOffset.UtcNow);
		}

		[Fact]
		public async Task Callback_Connected_EnablesStandardSiteAndEnsuresPublication()
		{
			var metaTags = new MetaTags
			{
				StandardSitePublicationUri = "at://did:plc:bbbbbbbbbbbbbbbbbbbbbbbb/site.standard.publication/3jzfcijpj2z2a"
			};
			var connection = new Mock<IAtProtoOAuthConnection>();
			connection.Setup(value => value.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(AccountDid);
			var files = new Mock<IFileSystemBinaryManager>();
			files.Setup(value => value.SaveMetaConfig(It.IsAny<MetaTags>())).Returns(true);
			files.Setup(value => value.SaveSiteConfig(It.IsAny<SiteConfig>())).Returns(true);
			var processor = new Mock<IAtprotoPublicationProcessor>();
			processor.Setup(value => value.EnsureStandardSitePublicationAsync(It.IsAny<SiteConfig>(), It.IsAny<MetaTags>(), It.IsAny<CancellationToken>()))
				.Returns(Task.CompletedTask);
			var siteConfig = new SiteConfig();
			var controller = CreateController(connection.Object, files.Object, metaTags, processor.Object, siteConfig: siteConfig);

			var result = await controller.Callback("oauth-state", CancellationToken.None);

			Assert.IsType<RedirectToActionResult>(result);
			Assert.True(siteConfig.EnableStandardSitePublication);
			Assert.Equal(string.Empty, metaTags.StandardSitePublicationUri);
			files.Verify(value => value.SaveSiteConfig(It.Is<SiteConfig>(saved => saved.EnableStandardSitePublication)), Times.Once);
			files.Verify(value => value.SaveMetaConfig(It.Is<MetaTags>(saved => saved.StandardSitePublicationUri == string.Empty)), Times.Once);
			processor.Verify(value => value.EnsureStandardSitePublicationAsync(siteConfig, metaTags, CancellationToken.None), Times.Once);
			Assert.Contains(AccountDid, Assert.IsType<string>(controller.TempData["SuccessMessage"]));
		}

		[Fact]
		public async Task Callback_StandardSiteSetupFails_ReportsConnectedAccountAndSetupError()
		{
			var metaTags = new MetaTags();
			var connection = new Mock<IAtProtoOAuthConnection>();
			connection.Setup(value => value.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(AccountDid);
			var files = new Mock<IFileSystemBinaryManager>();
			files.Setup(value => value.SaveMetaConfig(It.IsAny<MetaTags>())).Returns(true);
			files.Setup(value => value.SaveSiteConfig(It.IsAny<SiteConfig>())).Returns(true);
			var processor = new Mock<IAtprotoPublicationProcessor>();
			processor.Setup(value => value.EnsureStandardSitePublicationAsync(It.IsAny<SiteConfig>(), It.IsAny<MetaTags>(), It.IsAny<CancellationToken>()))
				.Returns(Task.FromException(new InvalidOperationException("Temporary publication failure.")));
			var siteConfig = new SiteConfig();
			var controller = CreateController(connection.Object, files.Object, metaTags, processor.Object, siteConfig: siteConfig);

			await controller.Callback("oauth-state", CancellationToken.None);

			Assert.True(siteConfig.EnableStandardSitePublication);
			Assert.Contains(AccountDid, Assert.IsType<string>(controller.TempData["SuccessMessage"]));
			Assert.Contains("Standard.site could not be set up", Assert.IsType<string>(controller.TempData["ErrorMessage"]));
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task Callback_ConfigurationSaveFails_ReportsErrorAndRestoresUnsavedState(bool saveMeta)
		{
			const string previousUri = "at://did:plc:bbbbbbbbbbbbbbbbbbbbbbbb/site.standard.publication/3jzfcijpj2z2a";
			var site = new SiteConfig();
			var meta = new MetaTags { StandardSitePublicationUri = previousUri };
			var connection = new Mock<IAtProtoOAuthConnection>();
			connection.Setup(value => value.CompleteAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(AccountDid);
			var files = new Mock<IFileSystemBinaryManager>();
			files.Setup(value => value.SaveMetaConfig(It.IsAny<MetaTags>())).Returns(saveMeta);
			files.Setup(value => value.SaveSiteConfig(It.IsAny<SiteConfig>())).Returns(false);
			var processor = new Mock<IAtprotoPublicationProcessor>();
			var controller = CreateController(connection.Object, files.Object, meta, processor.Object, siteConfig: site);

			await controller.Callback("state", CancellationToken.None);

			Assert.False(site.EnableStandardSitePublication);
			Assert.Equal(saveMeta ? string.Empty : previousUri, meta.StandardSitePublicationUri);
			files.Verify(value => value.SaveSiteConfig(It.IsAny<SiteConfig>()), saveMeta ? Times.Once : Times.Never);
			processor.Verify(value => value.EnsureStandardSitePublicationAsync(It.IsAny<SiteConfig>(), It.IsAny<MetaTags>(), It.IsAny<CancellationToken>()), Times.Never);
			Assert.Contains("could not be enabled", Assert.IsType<string>(controller.TempData["ErrorMessage"]));
		}

		[Fact]
		public async Task Disconnect_SiteConfigSaveFails_DoesNotRevokeOrDisable()
		{
			var site = new SiteConfig { EnableStandardSitePublication = true };
			var connection = new Mock<IAtProtoOAuthConnection>();
			var files = new Mock<IFileSystemBinaryManager>();
			files.Setup(value => value.SaveSiteConfig(It.IsAny<SiteConfig>())).Returns(false);
			var controller = CreateController(connection.Object, files.Object, new MetaTags(), Mock.Of<IAtprotoPublicationProcessor>(), siteConfig: site);

			await controller.Disconnect(CancellationToken.None);

			Assert.True(site.EnableStandardSitePublication);
			connection.Verify(value => value.DisconnectAsync(It.IsAny<CancellationToken>()), Times.Never);
			Assert.Contains("Disconnect encountered an error", Assert.IsType<string>(controller.TempData["ErrorMessage"]));
		}

		[Fact]
		public async Task Disconnect_DisablesStandardSiteBeforeRevokingAccount()
		{
			var siteConfig = new SiteConfig { EnableStandardSitePublication = true };
			var connection = new Mock<IAtProtoOAuthConnection>();
			connection.Setup(value => value.DisconnectAsync(It.IsAny<CancellationToken>()))
				.Callback(() => Assert.False(siteConfig.EnableStandardSitePublication))
				.Returns(Task.CompletedTask);
			var files = new Mock<IFileSystemBinaryManager>();
			files.Setup(value => value.SaveSiteConfig(It.IsAny<SiteConfig>())).Returns(true);
			var processor = new Mock<IAtprotoPublicationProcessor>();
			var controller = CreateController(connection.Object, files.Object, new MetaTags(), processor.Object, siteConfig: siteConfig);

			var result = await controller.Disconnect(CancellationToken.None);

			Assert.IsType<RedirectToActionResult>(result);
			Assert.False(siteConfig.EnableStandardSitePublication);
			files.Verify(value => value.SaveSiteConfig(It.Is<SiteConfig>(saved => !saved.EnableStandardSitePublication)), Times.Once);
			Assert.Equal("Bluesky disconnected.", controller.TempData["SuccessMessage"]);
		}

		private static AtProtoOAuthController CreateController(IAtProtoOAuthConnection connection, IFileSystemBinaryManager files, MetaTags metaTags, IAtprotoPublicationProcessor processor, IMapper mapper = null, SiteConfig siteConfig = null)
		{
			var siteConfigMonitor = new Mock<IOptionsMonitor<SiteConfig>>();
			siteConfigMonitor.SetupGet(value => value.CurrentValue).Returns(siteConfig ?? new SiteConfig
			{
				Root = "https://example.com/",
				Title = "Example blog",
				Description = "Example description"
			});
			var metaTagsMonitor = new Mock<IOptionsMonitor<MetaTags>>();
			metaTagsMonitor.SetupGet(value => value.CurrentValue).Returns(metaTags);
			var controller = new AtProtoOAuthController(
				connection,
				files,
				mapper ?? Mock.Of<IMapper>(),
				siteConfigMonitor.Object,
				metaTagsMonitor.Object,
				processor,
				NullLogger<AtProtoOAuthController>.Instance)
			{
				ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
				TempData = new TempDataDictionary(new DefaultHttpContext(), Mock.Of<ITempDataProvider>())
			};
			return controller;
		}
	}
}
