using System;
using System.Collections.Generic;
using DasBlog.Web.Models.BlogViewModels;
using DasBlog.Web.TagHelpers.Post;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Xunit;

namespace DasBlog.Tests.UnitTests.UI
{
	public class PostContentTagHelperTests
	{
		[Theory]
		[InlineData(false, "Full post content")]
		[InlineData(true, "Post description")]
		public void Process_DescriptionAvailable_UsesConfiguredContent(bool preferDescription, string expected)
		{
			var helper = new PostContentTagHelper
			{
				PreferDescription = preferDescription,
				Post = new PostViewModel
				{
					Description = "Post description",
					Content = "Full post content"
				}
			};
			var output = CreateOutput();

			helper.Process(CreateContext(), output);

			Assert.Equal(expected, output.Content.GetContent());
		}

		[Fact]
		public void Process_DefaultOptions_RendersFullContentWhenDescriptionIsAvailable()
		{
			var helper = new PostContentTagHelper
			{
				Post = new PostViewModel { Description = "Post description", Content = "<p>Full post content</p>" }
			};
			var output = CreateOutput();

			helper.Process(CreateContext(), output);

			Assert.Equal("<p>Full post content</p>", output.Content.GetContent());
		}

		[Fact]
		public void Process_DescriptionPreferredAndHtmlStripped_UsesExistingLengthLimit()
		{
			var helper = new PostContentTagHelper
			{
				PreferDescription = true,
				StripHtml = true,
				ContentLength = 12,
				Post = new PostViewModel { Description = "&lt;b&gt;Alpha beta gamma&lt;/b&gt;", Content = "Full post content" }
			};
			var output = CreateOutput();

			helper.Process(CreateContext(), output);

			Assert.Equal("Alpha beta ...", output.Content.GetContent());
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("   ")]
		public void Process_WhenDescriptionIsBlank_RendersPostContent(string description)
		{
			var helper = new PostContentTagHelper
			{
				PreferDescription = true,
				Post = new PostViewModel
				{
					Description = description,
					Content = "Full post content"
				}
			};
			var output = CreateOutput();

			helper.Process(CreateContext(), output);

			Assert.Equal("Full post content", output.Content.GetContent());
		}

		private static TagHelperContext CreateContext()
		{
			return new TagHelperContext(new TagHelperAttributeList(), new Dictionary<object, object>(), Guid.NewGuid().ToString("N"));
		}

		private static TagHelperOutput CreateOutput()
		{
			return new TagHelperOutput("post-content", new TagHelperAttributeList(), (_, _) =>
				System.Threading.Tasks.Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
		}
	}
}
