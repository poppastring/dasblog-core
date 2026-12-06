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
		[Fact]
		public void Process_WhenDescriptionIsAvailable_RendersDescription()
		{
			var helper = new PostContentTagHelper
			{
				Post = new PostViewModel
				{
					Description = "Post description",
					Content = "Full post content"
				}
			};
			var output = CreateOutput();

			helper.Process(CreateContext(), output);

			Assert.Equal("Post description", output.Content.GetContent());
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("   ")]
		public void Process_WhenDescriptionIsBlank_RendersPostContent(string description)
		{
			var helper = new PostContentTagHelper
			{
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
