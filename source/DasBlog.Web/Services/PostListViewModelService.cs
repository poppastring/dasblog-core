using System;
using System.Collections.Generic;
using System.Linq;
using AutoMapper;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.Site;
using DasBlog.Web.Models.BlogViewModels;
using Microsoft.Extensions.Caching.Memory;
using Quartz.Util;

namespace DasBlog.Web.Services
{
	public interface IPostListViewModelService
	{
		ListPostsViewModel GetHomePage(string acceptLanguage, MemoryCacheEntryOptions cacheSettings);
		void AddComments(ListPostsViewModel model);
	}

	public class PostListViewModelService : IPostListViewModelService
	{
		public const string FrontPageCacheKey = "CACHEKEY_FRONTPAGE";
		private readonly IBlogManager blogManager;
		private readonly ICommentManager commentManager;
		private readonly IDasBlogSettings settings;
		private readonly IMapper mapper;
		private readonly IMemoryCache memoryCache;
		private readonly IExternalEmbeddingHandler embeddingHandler;

		public PostListViewModelService(IBlogManager blogManager, ICommentManager commentManager, IDasBlogSettings settings,
			IMapper mapper, IMemoryCache memoryCache, IExternalEmbeddingHandler embeddingHandler)
		{
			this.blogManager = blogManager;
			this.commentManager = commentManager;
			this.settings = settings;
			this.mapper = mapper;
			this.memoryCache = memoryCache;
			this.embeddingHandler = embeddingHandler;
		}

		public ListPostsViewModel GetHomePage(string acceptLanguage, MemoryCacheEntryOptions cacheSettings)
		{
			if (memoryCache.TryGetValue(FrontPageCacheKey, out ListPostsViewModel model))
				return model;

			model = new ListPostsViewModel { Posts = HomePagePosts(acceptLanguage) };
			foreach (var post in model.Posts)
			{
				post.Content = embeddingHandler.InjectCategoryLinksAsync(post.Content).GetAwaiter().GetResult();
				post.Content = embeddingHandler.InjectIconsForBareLinksAsync(post.Content).GetAwaiter().GetResult();
			}
			AddComments(model);
			if (settings.SiteConfiguration.EnableStartPageCaching)
				memoryCache.Set(FrontPageCacheKey, model, cacheSettings);
			return model;
		}

		public void AddComments(ListPostsViewModel model)
		{
			foreach (var post in model.Posts)
			{
				post.Comments = new ListCommentsViewModel
				{
					Comments = commentManager.GetComments(post.EntryId, false)
						.Select(comment => mapper.Map<CommentViewModel>(comment)).ToList(),
					PostId = post.EntryId,
					PostDate = post.CreatedDateTime,
					CommentUrl = settings.GetCommentViewUrl(post.PermaLink),
					AllowComments = post.AllowComments
				};
			}
		}

		private IList<PostViewModel> HomePagePosts(string acceptLanguage)
		{
			IList<PostViewModel> posts = new List<PostViewModel>();
			if (!settings.SiteConfiguration.PostPinnedToHomePage.IsNullOrWhiteSpace()
				&& Guid.TryParse(settings.SiteConfiguration.PostPinnedToHomePage, out var postId))
			{
				var entry = blogManager.GetBlogPostByGuid(postId);
				if (entry != null)
					posts.Add(mapper.Map<PostViewModel>(entry));
			}
			else
			{
				posts = blogManager.GetFrontPagePosts(acceptLanguage)
					.Select(entry => mapper.Map<PostViewModel>(entry)).ToList();
			}
			return posts;
		}
	}
}
