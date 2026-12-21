using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.Settings;
using Moq;
using Xunit;

namespace DasBlog.Tests.UnitTests.Web
{
	public class StandardSiteDocumentTests
	{
		[Theory]
		[InlineData(true, true, true, true)]
		[InlineData(false, true, true, false)]
		[InlineData(true, false, true, false)]
		[InlineData(true, true, false, false)]
		public void SinglePost_DocumentLink_RequiresPublicPostAndValidPublication(bool isPublic, bool enabled, bool hasPublication, bool expected)
		{
			var settings = new Mock<IDasBlogSettings>();
			settings.SetupGet(value => value.SiteConfiguration).Returns(new SiteConfig());
			settings.SetupGet(value => value.MetaTags).Returns(new MetaTags
			{
				EnableStandardSitePublication = enabled,
				StandardSitePublicationUri = hasPublication ? "at://did:plc:abc/site.standard.publication/self" : null
			});
			var controller = new TestController(settings.Object);
			var post = new PostViewModel
			{
				IsPublic = isPublic,
				Content = "text",
				PermaLink = "post",
				StandardSiteDocumentUri = "at://did:plc:abc/site.standard.document/post"
			};

			controller.Render(post, true);

			Assert.Equal(expected ? post.StandardSiteDocumentUri : null, controller.ViewData["StandardSiteDocumentUri"]);
			controller.Render(post, false);
			Assert.Null(controller.ViewData["StandardSiteDocumentUri"]);
		}

		[Theory]
		[InlineData("at://did:plc:abc/site.standard.document/post", true)]
		[InlineData("at://bad/site.standard.document/post", false)]
		[InlineData("at://did:plc:abc/site.standard.document/..", false)]
		[InlineData("at://did:plc:abc/site.standard.publication/post", false)]
		public void DocumentUri_Editor_ValidatesRecordUri(string uri, bool expected)
		{
			var post = new PostViewModel { Title = "title", StandardSiteDocumentUri = uri };
			var errors = new List<ValidationResult>();
			Validator.TryValidateObject(post, new ValidationContext(post), errors, true);

			Assert.Equal(expected, errors.Count == 0);
		}

		[Fact]
		public void CompareTo_ProtocolMetadataOnly_DoesNotMarkContentModified()
		{
			var original = new newtelligence.DasBlog.Runtime.Entry { Title = "title", Content = "text" };
			var changed = new newtelligence.DasBlog.Runtime.Entry
			{
				Title = "title",
				Content = "text",
				PublishToBluesky = true,
				BlueskyPostUri = "at://did:plc:abc/app.bsky.feed.post/post",
				BlueskySummary = "summary",
				BlueskyImageUrl = "https://example.com/image.jpg",
				StandardSiteDocumentUri = "at://did:plc:abc/site.standard.document/post"
			};

			Assert.Equal(0, original.CompareTo(changed));
			changed.Content = "changed";
			Assert.Equal(1, original.CompareTo(changed));
		}

		private sealed class TestController : DasBlogBaseController
		{
			public TestController(IDasBlogSettings settings) : base(settings) { }

			public void Render(PostViewModel post, bool verifyDocument) => SinglePost(post, verifyDocument);
		}
	}
}
