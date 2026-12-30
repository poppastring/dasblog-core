using System;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.ConfigFile.Interfaces;
using DasBlog.Services.Site;
using DasBlog.Web.Controllers;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Controllers
{
	public class SiteControllerTest
	{
		[Fact]
		public void RobotsTxt_HttpsConfiguredRoot_UsesConfiguredRootWhenRequestIsHttp()
		{
			var controller = CreateController("https://example.com/blog/");
			controller.Request.Scheme = "http";
			controller.Request.Host = new HostString("example.com");
			controller.Request.PathBase = "/blog";

			var result = controller.RobotsTxt();

			var content = Assert.IsType<ContentResult>(result);
			Assert.Contains("Sitemap: https://example.com/blog/sitemap.xml", content.Content);
			Assert.Contains("Disallow: /blog/account/login", content.Content);
		}

		[Fact]
		public void RobotsTxt_NoConfiguredRoot_UsesRequestSchemeHostAndPathBase()
		{
			var controller = CreateController(null);
			controller.Request.Scheme = "http";
			controller.Request.Host = new HostString("internal.example.com", 8080);
			controller.Request.PathBase = "/blog";

			var result = controller.RobotsTxt();

			var content = Assert.IsType<ContentResult>(result);
			Assert.Contains("Sitemap: http://internal.example.com:8080/blog/sitemap.xml", content.Content);
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("  ")]
		public void StandardSitePublication_DisabledOrMissingUri_ReturnsNotFound(string uri)
		{
			var controller = CreateStandardSiteController(false, uri, "https://example.com/");
			var enabled = CreateStandardSiteController(true, uri, "https://example.com/");

			Assert.IsType<NotFoundResult>(controller.StandardSitePublication());
			Assert.IsType<NotFoundResult>(enabled.StandardSitePublication());
		}

		[Fact]
		public void StandardSitePublication_DisabledWithUri_ReturnsNotFound()
		{
			var controller = CreateStandardSiteController(false, "at://did:plc:abc/site.standard.publication/self", "https://example.com/");

			Assert.IsType<NotFoundResult>(controller.StandardSitePublication());
		}

		[Fact]
		public void StandardSitePublication_RootSite_ReturnsConfiguredUri()
		{
			var uri = "at://did:plc:abc/site.standard.publication/self";
			var controller = CreateStandardSiteController(true, uri, "https://example.com/");

			var result = Assert.IsType<ContentResult>(controller.StandardSitePublication());

			Assert.Equal(uri, result.Content);
			Assert.StartsWith("text/plain", result.ContentType);
		}

		[Fact]
		public void StandardSitePublication_PathBasedSite_MatchesPublicationPath()
		{
			var uri = "at://did:plc:abc/site.standard.publication/self";
			var controller = CreateStandardSiteController(true, uri, "https://example.com/blog/");

			var result = Assert.IsType<ContentResult>(controller.StandardSitePublication("blog"));
			Assert.Equal(uri, result.Content);
			Assert.IsType<NotFoundResult>(controller.StandardSitePublication("other"));
			Assert.IsType<NotFoundResult>(controller.StandardSitePublication("BLOG"));
			Assert.IsType<NotFoundResult>(controller.StandardSitePublication());
		}

		[Fact]
		public void StandardSitePublication_InvalidUri_ReturnsServerError()
		{
			var controller = CreateStandardSiteController(true, "at://did:plc:abc/wrong.collection/self", "https://example.com/");

			var result = Assert.IsType<ObjectResult>(controller.StandardSitePublication());
			Assert.Equal(StatusCodes.Status500InternalServerError, result.StatusCode);
		}

		[Theory]
		[InlineData(false, false)]
		[InlineData(false, true)]
		[InlineData(true, false)]
		[InlineData(true, true)]
		public void MicroSummary_PinnedHomePage_ReturnsSameTitleWithoutPoisoningCache(bool caching, bool homeFirst)
		{
			var pinnedId = Guid.NewGuid();
			var pinned = new Entry { EntryId = pinnedId.ToString(), Title = "Pinned post" };
			var latest = new Entry { EntryId = "latest", Title = "Latest post" };
			var blog = new Mock<IBlogManager>();
			blog.Setup(manager => manager.GetBlogPostByGuid(pinnedId)).Returns(pinned);
			blog.Setup(manager => manager.GetFrontPagePosts("en-US")).Returns(new EntryCollection { latest });
			var mapper = new Mock<IMapper>();
			mapper.Setup(value => value.Map<PostViewModel>(pinned))
				.Returns(() => new PostViewModel { EntryId = pinned.EntryId, Title = pinned.Title, Content = "original", PermaLink = "pinned" });
			mapper.Setup(value => value.Map<PostViewModel>(latest))
				.Returns(() => new PostViewModel { EntryId = latest.EntryId, Title = latest.Title, Content = "latest", PermaLink = "latest" });
			var comments = new Mock<ICommentManager>();
			comments.Setup(manager => manager.GetComments(pinned.EntryId, false)).Returns(new CommentCollection());
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(new SiteConfig
			{
				EnableStartPageCaching = caching,
				PostPinnedToHomePage = pinnedId.ToString()
			});
			settings.Setup(value => value.GetCommentViewUrl("pinned")).Returns("/comments/pinned");
			var embedding = new Mock<IExternalEmbeddingHandler>();
			embedding.Setup(value => value.InjectCategoryLinksAsync("original")).ReturnsAsync("linked");
			embedding.Setup(value => value.InjectIconsForBareLinksAsync("linked")).ReturnsAsync("prepared");
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var postLists = new PostListViewModelService(blog.Object, comments.Object, settings.Object, mapper.Object, cache, embedding.Object);
			var controller = new SiteController(Mock.Of<ISiteManager>(), settings.Object, postLists)
			{
				ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
			};
			controller.Request.Headers.AcceptLanguage = "en-US";
			if (homeFirst) postLists.GetHomePage("en-US", new MemoryCacheEntryOptions());

			var result = Assert.IsType<OkObjectResult>(controller.MicroSummary());
			var home = postLists.GetHomePage("en-US", new MemoryCacheEntryOptions());

			Assert.Equal("Pinned post", result.Value);
			var post = Assert.Single(home.Posts);
			Assert.Equal("Pinned post", post.Title);
			Assert.Equal("prepared", post.Content);
			Assert.Equal("/comments/pinned", post.Comments.CommentUrl);
			Assert.Equal(caching, cache.TryGetValue(PostListViewModelService.FrontPageCacheKey, out _));
			blog.Verify(manager => manager.GetFrontPagePosts(It.IsAny<string>()), Times.Never);
		}

		private static SiteController CreateStandardSiteController(bool enabled, string uri, string siteRoot)
		{
			var siteConfig = new Mock<ISiteConfig>();
			siteConfig.SetupGet(config => config.Root).Returns(siteRoot);
			siteConfig.SetupGet(config => config.EnableStandardSitePublication).Returns(enabled);
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(siteConfig.Object);
			settings.SetupGet(value => value.MetaTags).Returns(new MetaTags
			{
				StandardSitePublicationUri = uri
			});

			return new SiteController(Mock.Of<ISiteManager>(), settings.Object, Mock.Of<IPostListViewModelService>())
			{
				ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
			};
		}

		private static SiteController CreateController(string siteRoot)
		{
			var siteConfig = new Mock<ISiteConfig>();
			siteConfig.SetupGet(config => config.Root).Returns(siteRoot);
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(siteConfig.Object);

			return new SiteController(
				Mock.Of<ISiteManager>(),
				settings.Object,
				Mock.Of<IPostListViewModelService>())
			{
				ControllerContext = new ControllerContext
				{
					HttpContext = new DefaultHttpContext()
				}
			};
		}
	}
}
