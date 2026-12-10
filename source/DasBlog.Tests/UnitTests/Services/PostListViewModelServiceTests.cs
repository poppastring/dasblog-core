using System;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Services.Site;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Services;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class PostListViewModelServiceTests
	{
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void GetHomePage_CacheSetting_PreservesPreparedPostsAndExistingCacheKey(bool caching)
		{
			var entry = new Entry { EntryId = "post-id" };
			var blog = new Mock<IBlogManager>();
			blog.Setup(manager => manager.GetFrontPagePosts("en-US"))
				.Returns(new EntryCollection { entry });
			var mapper = new Mock<IMapper>();
			mapper.Setup(value => value.Map<PostViewModel>(entry))
				.Returns(() => new PostViewModel { EntryId = "post-id", PermaLink = "post-link", Content = "original" });
			var comments = new Mock<ICommentManager>();
			comments.Setup(manager => manager.GetComments("post-id", false)).Returns(new CommentCollection());
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(new SiteConfig
			{
				EnableStartPageCaching = caching,
				PostPinnedToHomePage = string.Empty
			});
			settings.Setup(value => value.GetCommentViewUrl("post-link")).Returns("/comments/post-link");
			var embedding = new Mock<IExternalEmbeddingHandler>();
			embedding.Setup(value => value.InjectCategoryLinksAsync("original")).ReturnsAsync("linked");
			embedding.Setup(value => value.InjectIconsForBareLinksAsync("linked")).ReturnsAsync("prepared");
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = new PostListViewModelService(blog.Object, comments.Object, settings.Object, mapper.Object, cache, embedding.Object);
			var cacheSettings = new MemoryCacheEntryOptions().SetSlidingExpiration(TimeSpan.FromMinutes(240));

			var first = service.GetHomePage("en-US", cacheSettings);
			var second = service.GetHomePage("en-US", cacheSettings);

			var post = Assert.Single(first.Posts);
			Assert.Equal("prepared", post.Content);
			Assert.Equal("/comments/post-link", post.Comments.CommentUrl);
			if (caching)
			{
				Assert.Same(first, second);
				cache.Remove("CACHEKEY_FRONTPAGE");
				Assert.NotSame(first, service.GetHomePage("en-US", cacheSettings));
			}
			else
			{
				Assert.NotSame(first, second);
			}
			blog.Verify(manager => manager.GetFrontPagePosts("en-US"), Times.Exactly(2));
			comments.Verify(manager => manager.GetComments("post-id", false), Times.Exactly(2));
		}

		[Fact]
		public void GetHomePage_PinnedPostMissing_DoesNotFallBackToFrontPage()
		{
			var postId = Guid.NewGuid();
			var blog = new Mock<IBlogManager>();
			blog.Setup(manager => manager.GetBlogPostByGuid(postId)).Returns((Entry)null);
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(new SiteConfig { PostPinnedToHomePage = postId.ToString() });
			using var cache = new MemoryCache(new MemoryCacheOptions());
			var service = new PostListViewModelService(blog.Object, Mock.Of<ICommentManager>(), settings.Object,
				Mock.Of<IMapper>(), cache, Mock.Of<IExternalEmbeddingHandler>());

			var result = service.GetHomePage("en-US", new MemoryCacheEntryOptions());

			Assert.Empty(result.Posts);
			blog.Verify(manager => manager.GetBlogPostByGuid(postId), Times.Once);
			blog.Verify(manager => manager.GetFrontPagePosts(It.IsAny<string>()), Times.Never);
		}
	}
}
