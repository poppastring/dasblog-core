using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.ConfigFile.Interfaces;
using DasBlog.Services.FileManagement;
using DasBlog.Services.Site;
using DasBlog.Web.Controllers;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services.Interfaces;
using DasBlog.Web.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Controllers
{
	public class BlogPostControllerTest
	{
		[Fact]
		public void Post_MissingPublicRoute_RendersBuiltInNotFoundPage_With404Status()
		{
			var blogManager = new Mock<IBlogManager>();
			blogManager.Setup(x => x.GetBlogPost("missing-route", null)).Returns((Entry)null);
			blogManager.Setup(x => x.GetStaticPage("missing-route")).Returns((StaticPage)null);
			blogManager.Setup(x => x.GetStaticPage("404")).Returns((StaticPage)null);

			var controller = CreateController(blogManager.Object);
			controller.ControllerContext = new ControllerContext
			{
				HttpContext = new DefaultHttpContext()
			};

			var result = controller.Post("missing-route", null, null, null);

			var viewResult = Assert.IsType<ViewResult>(result);
			Assert.Equal("NotFound", viewResult.ViewName);
			Assert.Equal(StatusCodes.Status404NotFound, controller.Response.StatusCode);
		}

		[Fact]
		public void Post_MissingPublicRoute_RendersCustom404Page_With404Status()
		{
			var blogManager = new Mock<IBlogManager>();
			blogManager.Setup(x => x.GetBlogPost("missing-route", null)).Returns((Entry)null);
			blogManager.Setup(x => x.GetStaticPage("missing-route")).Returns((StaticPage)null);
			blogManager.Setup(x => x.GetStaticPage("404")).Returns(new StaticPage
			{
				Name = "404",
				Content = "<p>Page not found.</p>"
			});

			var controller = CreateController(blogManager.Object);
			controller.ControllerContext = new ControllerContext
			{
				HttpContext = new DefaultHttpContext()
			};

			var result = controller.Post("missing-route", null, null, null);

			var viewResult = Assert.IsType<ViewResult>(result);
			Assert.Equal("LoadStaticPage", viewResult.ViewName);
			var model = Assert.IsType<StaticPageViewModel>(viewResult.Model);
			Assert.Equal("404", model.Name);
			Assert.Equal(StatusCodes.Status404NotFound, controller.Response.StatusCode);
		}

		[Fact]
		public void NotFoundPage_MissingRoute_RendersBuiltInNotFoundPage_With404Status()
		{
			var blogManager = new Mock<IBlogManager>();
			blogManager.Setup(x => x.GetBlogPost(It.IsAny<string>(), It.IsAny<DateTime?>())).Returns((Entry)null);
			blogManager.Setup(x => x.GetStaticPage("missing-route")).Returns((StaticPage)null);
			blogManager.Setup(x => x.GetStaticPage("404")).Returns((StaticPage)null);

			var controller = CreateController(blogManager.Object);
			controller.ControllerContext = new ControllerContext
			{
				HttpContext = new DefaultHttpContext()
			};

			var result = controller.NotFoundPage();

			var viewResult = Assert.IsType<ViewResult>(result);
			Assert.Equal("NotFound", viewResult.ViewName);
			Assert.Equal(StatusCodes.Status404NotFound, controller.Response.StatusCode);
		}

		[Fact]
		public async Task PreviewPost_UnsavedChanges_RendersThemedPreviewWithoutSaving()
		{
			var id = Guid.NewGuid();
			var entry = new Entry { EntryId = id.ToString(), Title = "Saved title" };
			var manager = new Mock<IBlogManager>();
			manager.Setup(x => x.GetEntryForEdit(id.ToString())).Returns(entry);
			var mapper = new Mock<IMapper>();
			mapper.Setup(x => x.Map<PostViewModel>(entry)).Returns(new PostViewModel
			{
				EntryId = id.ToString(),
				Title = entry.Title,
				Author = "author",
				PermaLink = "saved-post"
			});
			var embedding = new Mock<IExternalEmbeddingHandler>();
			embedding.Setup(x => x.InjectCategoryLinksAsync(It.IsAny<string>())).ReturnsAsync((string content) => content + " category");
			embedding.Setup(x => x.InjectDynamicEmbeddingsAsync(It.IsAny<string>())).ReturnsAsync((string content) => content + " embedding");
			embedding.Setup(x => x.InjectIconsForBareLinksAsync(It.IsAny<string>())).ReturnsAsync((string content) => content + " icon");
			var controller = CreateController(manager.Object, postMapper: mapper.Object, embeddingHandler: embedding.Object,
				pinnedPostId: Guid.NewGuid().ToString(), summary: true);
			var submitted = new PostViewModel
			{
				EntryId = id.ToString(),
				Title = "Unsaved title",
				Content = "<p>Unsaved content</p>",
				Description = "Unsaved description",
				HeroImageUrl = "/new-image.png",
				HeroImageAlt = "New image",
				AllCategories = new List<CategoryViewModel>
				{
					new CategoryViewModel { Category = "Selected", Checked = true },
					new CategoryViewModel { Category = "Unselected", Checked = false }
				}
			};

			var result = Assert.IsType<ViewResult>(await controller.PreviewPost(submitted));
			var preview = Assert.Single(Assert.IsType<ListPostsViewModel>(result.Model).Posts);

			Assert.Equal("PreviewPost", result.ViewName);
			Assert.Equal("_BlogPage", result.ViewData["PreviewTemplate"]);
			Assert.Equal("Unsaved title", preview.Title);
			Assert.Equal("<p>Unsaved content</p> category embedding icon", preview.Content);
			Assert.Equal("Unsaved description", preview.Description);
			Assert.Equal("/new-image.png", preview.ImageUrl);
			Assert.Equal("New image", preview.ImageAlt);
			Assert.Equal("Selected", Assert.Single(preview.Categories).Category);
			Assert.Equal("saved-post", preview.PermaLink);
			Assert.Null(preview.Comments);
			manager.Verify(x => x.UpdateEntry(It.IsAny<Entry>()), Times.Never);
		}

		[Theory]
		[InlineData(false, "_BlogPage")]
		[InlineData(true, "_BlogPageSummary")]
		public async Task PreviewPost_PinnedPost_UsesConfiguredHomeTemplate(bool summary, string expectedTemplate)
		{
			var id = Guid.NewGuid();
			var entry = new Entry { EntryId = id.ToString() };
			var manager = new Mock<IBlogManager>();
			manager.Setup(x => x.GetEntryForEdit(id.ToString())).Returns(entry);
			var mapper = new Mock<IMapper>();
			mapper.Setup(x => x.Map<PostViewModel>(entry)).Returns(new PostViewModel { EntryId = entry.EntryId });
			var embedding = new Mock<IExternalEmbeddingHandler>();
			embedding.Setup(x => x.InjectCategoryLinksAsync(It.IsAny<string>())).ReturnsAsync((string content) => content);
			embedding.Setup(x => x.InjectDynamicEmbeddingsAsync(It.IsAny<string>())).ReturnsAsync((string content) => content);
			embedding.Setup(x => x.InjectIconsForBareLinksAsync(It.IsAny<string>())).ReturnsAsync((string content) => content);
			var controller = CreateController(manager.Object, postMapper: mapper.Object, embeddingHandler: embedding.Object,
				pinnedPostId: id.ToString("B"), summary: summary);

			var result = Assert.IsType<ViewResult>(await controller.PreviewPost(new PostViewModel
			{
				EntryId = id.ToString(), Title = "Unsaved title", Content = "Unsaved content"
			}));

			Assert.Equal("PreviewPost", result.ViewName);
			Assert.Equal(expectedTemplate, result.ViewData["PreviewTemplate"]);
			Assert.Equal("Example Blog", result.ViewData["PageTitle"]);
			Assert.Equal("Unsaved content", Assert.Single(Assert.IsType<ListPostsViewModel>(result.Model).Posts).Content);
			manager.Verify(x => x.UpdateEntry(It.IsAny<Entry>()), Times.Never);
		}

		[Theory]
		[InlineData(false)]
		[InlineData(true)]
		public void PublicPost_PinnedPost_RedirectsToHome(bool guidRoute)
		{
			var id = Guid.NewGuid();
			var entry = new Entry { EntryId = id.ToString() };
			var manager = new Mock<IBlogManager>();
			manager.Setup(x => x.GetBlogPost("pinned", null)).Returns(entry);
			manager.Setup(x => x.GetBlogPostByGuid(id)).Returns(entry);
			var controller = CreateController(manager.Object, pinnedPostId: id.ToString("B"));

			var result = guidRoute ? controller.PostGuid(id) : controller.Post("pinned", null, null, null);

			var redirect = Assert.IsType<RedirectToActionResult>(result);
			Assert.Equal("Home", redirect.ControllerName);
			Assert.Equal("Index", redirect.ActionName);
			Assert.False(redirect.Permanent);
		}

		[Theory]
		[InlineData("not-a-guid")]
		[InlineData("f59c153f-26be-4c28-a7de-2f4b121a8721")]
		public async Task PreviewPost_InvalidOrMissingPost_ReturnsNotFound(string id)
		{
			var manager = new Mock<IBlogManager>();
			var controller = CreateController(manager.Object);

			var result = await controller.PreviewPost(new PostViewModel { EntryId = id });

			Assert.IsType<NotFoundResult>(result);
			manager.Verify(x => x.UpdateEntry(It.IsAny<Entry>()), Times.Never);
		}

		[Fact]
		public void UploadImage_Subfolder_SavesFileInSelectedDirectory()
		{
			var binaryManager = new Mock<IFileSystemBinaryManager>();
			binaryManager.Setup(manager => manager.SaveFile(It.IsAny<Stream>(), "gallery/photo.png"))
				.Returns("/content/binary/gallery/photo.png");
			var pathResolver = new Mock<IDasBlogPathResolver>();
			pathResolver.SetupGet(resolver => resolver.BinariesPath)
				.Returns(Path.Combine(Path.GetTempPath(), "dasblog-binary-test"));
			var controller = CreateController(Mock.Of<IBlogManager>(), binaryManager.Object, pathResolver.Object);
			var image = new FormFile(new MemoryStream(new byte[] { 1 }), 0, 1, "files", "photo.png");

			var result = controller.UploadImage(image, "/gallery/");

			Assert.IsType<JsonResult>(result);
			binaryManager.Verify(manager => manager.SaveFile(It.IsAny<Stream>(), "gallery/photo.png"), Times.Once);
		}

		[Fact]
		public void UploadImage_Pdf_SavesFileInSelectedDirectory()
		{
			var binaryManager = new Mock<IFileSystemBinaryManager>();
			binaryManager.Setup(manager => manager.SaveFile(It.IsAny<Stream>(), "gallery/guide.pdf"))
				.Returns("/content/binary/gallery/guide.pdf");
			var pathResolver = new Mock<IDasBlogPathResolver>();
			pathResolver.SetupGet(resolver => resolver.BinariesPath)
				.Returns(Path.Combine(Path.GetTempPath(), "dasblog-binary-test"));
			var controller = CreateController(Mock.Of<IBlogManager>(), binaryManager.Object, pathResolver.Object);
			var pdf = new FormFile(new MemoryStream(new byte[] { 1 }), 0, 1, "files", "guide.pdf");

			var result = controller.UploadImage(pdf, "/gallery/");

			Assert.IsType<JsonResult>(result);
			binaryManager.Verify(manager => manager.SaveFile(It.IsAny<Stream>(), "gallery/guide.pdf"), Times.Once);
		}

		[Fact]
		public void UploadImage_UnsupportedExtension_ReturnsBadRequest()
		{
			var binaryManager = new Mock<IFileSystemBinaryManager>();
			var pathResolver = new Mock<IDasBlogPathResolver>();
			pathResolver.SetupGet(resolver => resolver.BinariesPath)
				.Returns(Path.Combine(Path.GetTempPath(), "dasblog-binary-test"));
			var controller = CreateController(Mock.Of<IBlogManager>(), binaryManager.Object, pathResolver.Object);
			var file = new FormFile(new MemoryStream(new byte[] { 1 }), 0, 1, "files", "notes.txt");

			var result = controller.UploadImage(file);

			Assert.IsType<BadRequestObjectResult>(result);
			binaryManager.Verify(manager => manager.SaveFile(It.IsAny<Stream>(), It.IsAny<string>()), Times.Never);
		}

		[Fact]
		public void UploadImage_PathOutsideBinaryDirectory_ReturnsBadRequest()
		{
			var binaryManager = new Mock<IFileSystemBinaryManager>();
			var pathResolver = new Mock<IDasBlogPathResolver>();
			pathResolver.SetupGet(resolver => resolver.BinariesPath)
				.Returns(Path.Combine(Path.GetTempPath(), "dasblog-binary-test"));
			var controller = CreateController(Mock.Of<IBlogManager>(), binaryManager.Object, pathResolver.Object);
			var image = new FormFile(new MemoryStream(new byte[] { 1 }), 0, 1, "files", "photo.png");

			var result = controller.UploadImage(image, "../outside");

			Assert.IsType<BadRequestObjectResult>(result);
			binaryManager.Verify(manager => manager.SaveFile(It.IsAny<Stream>(), It.IsAny<string>()), Times.Never);
		}

		[Theory]
		[InlineData("../outside")]
		[InlineData("nested/folder")]
		[InlineData("folder:name")]
		[InlineData(" ")]
		public void CreateImageFolder_InvalidName_ReturnsBadRequest(string name)
		{
			var controller = CreateController(Mock.Of<IBlogManager>());

			var result = controller.CreateImageFolder("/", name);

			Assert.IsType<BadRequestObjectResult>(result);
		}

		[Fact]
		public void CreateImageFolder_PathOutsideBinaryDirectory_ReturnsBadRequest()
		{
			var controller = CreateController(Mock.Of<IBlogManager>());

			var result = controller.CreateImageFolder("../outside", "new-folder");

			Assert.IsType<BadRequestObjectResult>(result);
		}

		private static BlogPostController CreateController(
			IBlogManager blogManager,
			IFileSystemBinaryManager binaryManager = null,
			IDasBlogPathResolver pathResolver = null,
			IMapper postMapper = null,
			IExternalEmbeddingHandler embeddingHandler = null,
			string pinnedPostId = null,
			bool summary = false)
		{
			var settings = new Mock<IDasBlogSettings>();
			var siteConfig = new Mock<ISiteConfig>();
			var metaTags = new Mock<IMetaTags>();
			siteConfig.SetupGet(config => config.PostPinnedToHomePage).Returns(pinnedPostId);
			siteConfig.SetupGet(config => config.ShowItemSummaryInAggregatedViews).Returns(summary);
			siteConfig.SetupGet(config => config.Title).Returns("Example Blog");
			siteConfig.SetupGet(config => config.Copyright).Returns("Example Author");
			siteConfig.SetupGet(config => config.Root).Returns("https://example.com/");
			metaTags.SetupGet(tags => tags.MetaDescription).Returns("Example description");
			metaTags.SetupGet(tags => tags.MetaKeywords).Returns("example, blog");
			metaTags.SetupGet(tags => tags.TwitterCreator).Returns("@example");
			metaTags.SetupGet(tags => tags.TwitterImage).Returns("https://example.com/image.png");
			metaTags.SetupGet(tags => tags.TwitterSite).Returns("@example");
			metaTags.SetupGet(tags => tags.TwitterCard).Returns("summary");
			settings.SetupGet(value => value.SiteConfiguration).Returns(siteConfig.Object);
			settings.SetupGet(value => value.MetaTags).Returns(metaTags.Object);
			settings.Setup(value => value.RelativeToRoot(It.IsAny<string>()))
				.Returns((string path) => "https://example.com/" + path.TrimStart('/'));

			var mapper = new Mock<IMapper>();
			mapper.Setup(m => m.Map<StaticPageViewModel>(It.IsAny<StaticPage>()))
				.Returns((StaticPage page) => new StaticPageViewModel
				{
					Name = page.Name,
					Content = page.Content
				});

			var defaultPathResolver = new Mock<IDasBlogPathResolver>();
			defaultPathResolver.SetupGet(resolver => resolver.BinariesPath)
				.Returns(Path.Combine(Path.GetTempPath(), "dasblog-binary-test"));

			return new BlogPostController(
				blogManager,
				Mock.Of<ICommentManager>(),
				Mock.Of<ISearchManager>(),
				new HttpContextAccessor { HttpContext = new DefaultHttpContext() },
				settings.Object,
				postMapper ?? mapper.Object,
				Mock.Of<ICategoryManager>(),
				binaryManager ?? Mock.Of<IFileSystemBinaryManager>(),
				Mock.Of<ILogger<BlogPostController>>(),
				Mock.Of<IBlogPostViewModelCreator>(),
				new MemoryCache(new MemoryCacheOptions()),
				embeddingHandler ?? Mock.Of<IExternalEmbeddingHandler>(),
				pathResolver ?? defaultPathResolver.Object);
		}
	}
}
