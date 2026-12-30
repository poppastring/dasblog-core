using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using DasBlog.Services.ConfigFile;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace DasBlog.Web.Models.BlogViewModels
{
	public class PostViewModel
	{
		[Required]
		[MinLength(1)]
		public string Title { get; set; }

		[DataType(DataType.MultilineText)]
		public string Content { get; set; }

		[DataType(DataType.MultilineText)]
		public string Description { get; set; }

		public string Author { get; set; }

		public string PermaLink { get; set; }

		public string EntryId { get; set; }

		// categories associated with this blog post
		public IList<CategoryViewModel> Categories { get; set; } = new List<CategoryViewModel>();

		// all categories currently available on this blog
		public IList<CategoryViewModel> AllCategories { get; set; } = new List<CategoryViewModel>();

		public string NewCategory { get; set; }

		[Display(Name = "Allow Comments")]
		public bool AllowComments { get; set; }

		public int CommentCount { get; set; }

		[Display(Name = "Is Public")]
		public bool IsPublic { get; set; }

		public bool Syndicated { get; set; }

		[Display(Name = "Date Created")]
		public DateTime CreatedDateTime { get; set; }

		[Display(Name = "Date Modified")]
		public DateTime ModifiedDateTime { get; set; }

		public ListCommentsViewModel Comments { get; set; }

		public IFormFile Image { get; set; }
		public string Language { get; set; }

		public IEnumerable<SelectListItem> Languages { get; set; } = new List<SelectListItem>();

		public string ImageUrl { get; set; } = string.Empty;

		public string VideoUrl { get; set; } = string.Empty;

		public int Order { get; set; } = 0;

		public List<string> ErrorMessages { get; set; }

		public string ImageAlt { get; set; } = string.Empty;

		/// <summary>
		/// Explicitly chosen hero image URL persisted on the underlying entry.
		/// Bound by the editor UI. When empty, the resolved <see cref="ImageUrl"/>
		/// falls back to in-content hero detection.
		/// </summary>
		[Display(Name = "Hero Image URL")]
		public string HeroImageUrl { get; set; } = string.Empty;

		/// <summary>
		/// Alt text that accompanies <see cref="HeroImageUrl"/>.
		/// </summary>
		[Display(Name = "Hero Image Alt Text")]
		public string HeroImageAlt { get; set; } = string.Empty;

		[Display(Name = "Publish to Bluesky")]
		public bool PublishToBluesky { get; set; }

		[Display(Name = "Bluesky post AT URI")]
		[StringLength(2048)]
		[RegularExpression(@"at://[a-zA-Z0-9._:%-]+/app\.bsky\.feed\.post/[a-zA-Z0-9._~:-]+", ErrorMessage = "Enter a Bluesky post AT URI.")]
		public string BlueskyPostUri { get; set; }

		[Display(Name = "Standard.site document AT URI")]
		[StringLength(2048)]
		[CustomValidation(typeof(PostViewModel), nameof(ValidateStandardSiteDocumentUri))]
		public string StandardSiteDocumentUri { get; set; }

		public static ValidationResult ValidateStandardSiteDocumentUri(string value, ValidationContext context)
		{
			return string.IsNullOrWhiteSpace(value) || MetaTags.IsValidDocumentUri(value)
				? ValidationResult.Success
				: new ValidationResult("Enter a valid Standard.site document AT URI.");
		}
	}
}
