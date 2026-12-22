using System;
using System.Threading;
using System.Threading.Tasks;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services.AtProto;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Controllers;
using DasBlog.Web.Services;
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
			var processor = new Mock<IAtprotoPublicationProcessor>();
			processor.Setup(value => value.EnsureStandardSitePublicationAsync(It.IsAny<SiteConfig>(), It.IsAny<MetaTags>(), It.IsAny<CancellationToken>()))
				.Returns(Task.CompletedTask);
			var controller = CreateController(connection.Object, files.Object, metaTags, processor.Object);

			var result = await controller.Callback("oauth-state", CancellationToken.None);

			Assert.IsType<RedirectToActionResult>(result);
			Assert.True(metaTags.EnableStandardSitePublication);
			Assert.Equal(string.Empty, metaTags.StandardSitePublicationUri);
			files.Verify(value => value.SaveMetaConfig(It.Is<MetaTags>(saved => saved.EnableStandardSitePublication && saved.StandardSitePublicationUri == string.Empty)), Times.Once);
			processor.Verify(value => value.EnsureStandardSitePublicationAsync(It.IsAny<SiteConfig>(), metaTags, CancellationToken.None), Times.Once);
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
			var processor = new Mock<IAtprotoPublicationProcessor>();
			processor.Setup(value => value.EnsureStandardSitePublicationAsync(It.IsAny<SiteConfig>(), It.IsAny<MetaTags>(), It.IsAny<CancellationToken>()))
				.Returns(Task.FromException(new InvalidOperationException("Temporary publication failure.")));
			var controller = CreateController(connection.Object, files.Object, metaTags, processor.Object);

			await controller.Callback("oauth-state", CancellationToken.None);

			Assert.True(metaTags.EnableStandardSitePublication);
			Assert.Contains(AccountDid, Assert.IsType<string>(controller.TempData["SuccessMessage"]));
			Assert.Contains("Standard.site could not be set up", Assert.IsType<string>(controller.TempData["ErrorMessage"]));
		}

		[Fact]
		public async Task Disconnect_DisablesStandardSiteBeforeRevokingAccount()
		{
			var metaTags = new MetaTags { EnableStandardSitePublication = true };
			var connection = new Mock<IAtProtoOAuthConnection>();
			connection.Setup(value => value.DisconnectAsync(It.IsAny<CancellationToken>()))
				.Callback(() => Assert.False(metaTags.EnableStandardSitePublication))
				.Returns(Task.CompletedTask);
			var files = new Mock<IFileSystemBinaryManager>();
			files.Setup(value => value.SaveMetaConfig(It.IsAny<MetaTags>())).Returns(true);
			var processor = new Mock<IAtprotoPublicationProcessor>();
			var controller = CreateController(connection.Object, files.Object, metaTags, processor.Object);

			var result = await controller.Disconnect(CancellationToken.None);

			Assert.IsType<RedirectToActionResult>(result);
			Assert.False(metaTags.EnableStandardSitePublication);
			Assert.Equal("Bluesky disconnected.", controller.TempData["SuccessMessage"]);
		}

		private static AtProtoOAuthController CreateController(IAtProtoOAuthConnection connection, IFileSystemBinaryManager files, MetaTags metaTags, IAtprotoPublicationProcessor processor, IMapper mapper = null)
		{
			var siteConfigMonitor = new Mock<IOptionsMonitor<SiteConfig>>();
			siteConfigMonitor.SetupGet(value => value.CurrentValue).Returns(new SiteConfig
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
