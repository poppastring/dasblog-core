using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Playwright;
using newtelligence.DasBlog.Runtime;
using Xunit;

namespace DasBlog.Test.Integration
{
	public class RichEditorUiTests
	{
		[SkippableTheory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task EditLongPost_ClickNearBottom_KeepsScrollPosition(bool sourceMode)
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			using var playwright = await Playwright.CreateAsync();
			await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
			var page = await browser.NewPageAsync();
			await page.RouteAsync("http://editor-test.local/**", route => route.FulfillAsync(new RouteFulfillOptions
			{
				ContentType = "text/html",
				Body = "<!DOCTYPE html><html><body><form><textarea id='editor'></textarea></form></body></html>"
			}));
			await page.GotoAsync("http://editor-test.local/");
			await page.AddStyleTagAsync(new PageAddStyleTagOptions { Url = "https://cdn.jsdelivr.net/npm/jodit@4.19.10/es2021/jodit.min.css" });
			await page.AddScriptTagAsync(new PageAddScriptTagOptions { Url = "https://cdn.jsdelivr.net/npm/jodit@4.19.10/es2021/jodit.min.js" });
			await ImageBrowserUiTests.InitializeEditorAsync(page);
			await page.EvaluateAsync(@"sourceMode => {
				const editor = window.dasBlogEditor;
				editor.value = Array.from({ length: 200 }, (_, i) => '<p>Paragraph ' + i + ': A long post needs to remain scrollable while editing its content.</p>').join('\n');
				editor.setMode(sourceMode ? Jodit.MODE_SOURCE : Jodit.MODE_WYSIWYG);
			}", sourceMode);

			var workplace = page.Locator(".jodit-workplace");
			var scrollableElements = await workplace.EvaluateAsync<string[]>(@"workplace => [workplace, ...workplace.querySelectorAll('*')]
				.filter(element => element.clientHeight > 0 && element.scrollHeight > element.clientHeight && ['auto', 'scroll'].includes(getComputedStyle(element).overflowY))
				.map(element => element.className)");
			Assert.Single(scrollableElements);
			var bounds = await workplace.BoundingBoxAsync();
			await page.Mouse.MoveAsync(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
			await page.Mouse.WheelAsync(0, 100000);
			const string scrollPosition = @"() => Array.from(document.querySelectorAll('.jodit-workplace, .jodit-source, .jodit-source__mirror, .jodit-wysiwyg')).reduce((total, element) => total + element.scrollTop, 0)";
			await page.WaitForFunctionAsync($"() => ({scrollPosition})() > 1000");
			var before = await page.EvaluateAsync<double>(scrollPosition);
			await page.Mouse.ClickAsync(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height - 30);
			await page.Keyboard.TypeAsync("BOTTOM_EDIT");
			await page.WaitForFunctionAsync("() => window.dasBlogEditor.value.includes('BOTTOM_EDIT')");

			var after = await page.EvaluateAsync<double>(scrollPosition);
			Assert.True(after >= before - 100, $"Editor scrolled from {before} to {after} after clicking and typing near the bottom (source mode: {sourceMode}).");
			var html = await page.EvaluateAsync<string>("() => window.dasBlogEditor.value");
			Assert.True(html.IndexOf("BOTTOM_EDIT", System.StringComparison.Ordinal) > html.Length / 2, "The edit should remain near the bottom of the post.");
		}

		[SkippableTheory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task SavePost_RestoresEditorModeAndPosition(bool sourceMode)
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			var directory = new DirectoryInfo(AppContext.BaseDirectory);
			while (directory != null && !File.Exists(Path.Combine(directory.FullName, "DasBlog.Web", "wwwroot", "js", "post-editor-state.js")))
				directory = directory.Parent;
			Assert.NotNull(directory);
			var script = await File.ReadAllTextAsync(Path.Combine(directory.FullName, "DasBlog.Web", "wwwroot", "js", "post-editor-state.js"));
			var content = string.Join("\n", Enumerable.Range(0, 200).Select(i => $"<p>Paragraph {i}: Long post content for the editor.</p>"));
			var html = "<!DOCTYPE html><html><body><div style='height:300px'></div><form id='EditPostForm' method='post' action='/post/1/edit'><textarea id='editor' name='content'>"
				+ WebUtility.HtmlEncode(content) + "</textarea><button id='hiddenSaveButton' type='submit'>Save</button></form><div style='height:1000px'></div></body></html>";
			using var playwright = await Playwright.CreateAsync();
			await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
			var page = await browser.NewPageAsync();
			var posted = false;
			await page.RouteAsync("http://editor-test.local/**", async route =>
			{
				if (route.Request.Method == "POST") posted = true;
				await route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/html", Body = html });
			});

			async Task InitializeAsync()
			{
				await page.AddStyleTagAsync(new PageAddStyleTagOptions { Url = "https://cdn.jsdelivr.net/npm/jodit@4.19.10/es2021/jodit.min.css" });
				await page.AddScriptTagAsync(new PageAddScriptTagOptions { Url = "https://cdn.jsdelivr.net/npm/jodit@4.19.10/es2021/jodit.min.js" });
				await ImageBrowserUiTests.InitializeEditorAsync(page);
				await page.AddScriptTagAsync(new PageAddScriptTagOptions { Content = script });
			}

			await page.GotoAsync("http://editor-test.local/post/1/edit");
			await InitializeAsync();
			await page.EvaluateAsync(@"source => {
				window.dasBlogEditor.setMode(source ? Jodit.MODE_SOURCE : Jodit.MODE_WYSIWYG);
				const area = [...document.querySelectorAll('.jodit-workplace, .jodit-source, .jodit-source__mirror, .jodit-wysiwyg')]
					.find(element => element.scrollHeight > element.clientHeight && ['auto', 'scroll'].includes(getComputedStyle(element).overflowY));
				area.scrollTop = area.scrollHeight * 0.6;
				window.scrollTo(0, 200);
			}", sourceMode);
			const string scrollPosition = "() => Array.from(document.querySelectorAll('.jodit-workplace, .jodit-source, .jodit-source__mirror, .jodit-wysiwyg')).reduce((total, element) => total + element.scrollTop, 0)";
			var before = await page.EvaluateAsync<double>(scrollPosition);
			Assert.True(before > 1000);
			await page.RunAndWaitForNavigationAsync(() => page.EvaluateAsync("() => document.getElementById('hiddenSaveButton').click()"));
			Assert.True(posted);
			await InitializeAsync();
			await page.WaitForFunctionAsync($"() => ({scrollPosition})() > 1000");
			var after = await page.EvaluateAsync<double>(scrollPosition);
			Assert.InRange(after, before - 100, before + 100);
			Assert.Equal(sourceMode, await page.EvaluateAsync<bool>("() => window.dasBlogEditor.getMode() === Jodit.MODE_SOURCE"));
			Assert.InRange(await page.EvaluateAsync<double>("() => window.scrollY"), 190, 210);
			Assert.Null(await page.EvaluateAsync<string>("() => sessionStorage.getItem('dasblog-post-editor:' + location.pathname)"));
		}
	}
}
