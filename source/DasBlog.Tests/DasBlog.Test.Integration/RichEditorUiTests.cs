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
		[InlineData("post", false)]
		[InlineData("post", true)]
		[InlineData("about", false)]
		[InlineData("about", true)]
		[InlineData("404", false)]
		[InlineData("404", true)]
		public async Task SaveRichEditor_RestoresEditorModeAndPosition(string pageName, bool sourceMode)
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			var directory = new DirectoryInfo(AppContext.BaseDirectory);
			while (directory != null && !File.Exists(Path.Combine(directory.FullName, "DasBlog.Web", "wwwroot", "js", "editor-state.js")))
				directory = directory.Parent;
			Assert.NotNull(directory);
			var script = await File.ReadAllTextAsync(Path.Combine(directory.FullName, "DasBlog.Web", "wwwroot", "js", "editor-state.js"));
			var content = string.Join("\n", Enumerable.Range(0, 200).Select(i => $"<p>Paragraph {i}: Long post content for the editor.</p>"));
			var isPost = pageName == "post";
			var path = isPost ? "/post/1/edit" : $"/staticpages/edit/{pageName}";
			var controlId = isPost ? "editor" : "static-page-content";
			var saveId = isPost ? "hiddenSaveButton" : "static-page-save";
			var formId = isPost ? " id='EditPostForm'" : string.Empty;
			var html = $"<!DOCTYPE html><html><body><div style='height:300px'></div><form{formId} method='post' action='{path}'><textarea id='{controlId}' name='content'>"
				+ WebUtility.HtmlEncode(content) + $"</textarea><button id='{saveId}' type='submit'>Save</button></form><div style='height:1000px'></div></body></html>";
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
				await ImageBrowserUiTests.InitializeEditorAsync(page, controlId);
				await page.AddScriptTagAsync(new PageAddScriptTagOptions { Content = script });
			}

			await page.GotoAsync("http://editor-test.local" + path);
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
			const string scrollDetails = "() => JSON.stringify([...document.querySelectorAll('.jodit-workplace, .jodit-source, .jodit-source__mirror, .jodit-wysiwyg')].map(e => ({name: e.className, top: e.scrollTop, overflow: getComputedStyle(e).overflowY, height: e.clientHeight, total: e.scrollHeight})))";
			var beforeDetails = await page.EvaluateAsync<string>(scrollDetails);
			Assert.True(before > 1000);
			await page.RunAndWaitForNavigationAsync(() => page.EvaluateAsync("id => document.getElementById(id).click()", saveId));
			Assert.True(posted);
			await InitializeAsync();
			await page.WaitForFunctionAsync($"expected => Math.abs(({scrollPosition})() - expected) <= 100", before);
			var after = await page.EvaluateAsync<double>(scrollPosition);
			Assert.True(Math.Abs(after - before) <= 100, $"Scroll changed from {before} ({beforeDetails}) to {after} ({await page.EvaluateAsync<string>(scrollDetails)}).");
			Assert.Equal(sourceMode, await page.EvaluateAsync<bool>("() => window.dasBlogEditor.getMode() === Jodit.MODE_SOURCE"));
			Assert.InRange(await page.EvaluateAsync<double>("() => window.scrollY"), 190, 210);
			Assert.Null(await page.EvaluateAsync<string>("() => sessionStorage.getItem('dasblog-editor:' + location.pathname)"));
		}

		[SkippableTheory]
		[InlineData(false)]
		[InlineData(true)]
		public async Task SaveThemeFile_RestoresPositionForSameFile(bool keyboardSave)
		{
			Skip.If(AreWe.InDockerOrBuildServer);
			var directory = new DirectoryInfo(AppContext.BaseDirectory);
			while (directory != null && !File.Exists(Path.Combine(directory.FullName, "DasBlog.Web", "wwwroot", "js", "editor-state.js")))
				directory = directory.Parent;
			Assert.NotNull(directory);
			var webRoot = Path.Combine(directory.FullName, "DasBlog.Web", "wwwroot");
			var script = await File.ReadAllTextAsync(Path.Combine(webRoot, "js", "editor-state.js"));
			var codeMirror = await File.ReadAllTextAsync(Path.Combine(webRoot, "lib", "codemirror", "5.65.16", "codemirror.min.js"));
			var css = await File.ReadAllTextAsync(Path.Combine(webRoot, "lib", "codemirror", "5.65.16", "codemirror.min.css"));
			var content = string.Join("\n", Enumerable.Range(0, 300).Select(i => $"Line {i}: theme file content"));
			var html = "<!DOCTYPE html><html><body><div style='height:300px'></div><form method='post' action='/admin/themes/edit/custom/file'>"
				+ "<input name='RelativePath' value='_Layout.cshtml' type='hidden'><textarea id='theme-file-content' name='Content'>"
				+ WebUtility.HtmlEncode(content) + "</textarea><button id='theme-file-save' type='submit'>Save</button></form><div style='height:1000px'></div></body></html>";
			using var playwright = await Playwright.CreateAsync();
			await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
			var page = await browser.NewPageAsync();
			await page.RouteAsync("http://editor-test.local/**", route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/html", Body = html }));

			async Task InitializeAsync()
			{
				await page.AddStyleTagAsync(new PageAddStyleTagOptions { Content = css });
				await page.AddScriptTagAsync(new PageAddScriptTagOptions { Content = codeMirror });
				await page.EvaluateAsync("() => { const editor = CodeMirror.fromTextArea(document.getElementById('theme-file-content'), { lineNumbers: true }); editor.setSize(null, 500); }");
				await page.AddScriptTagAsync(new PageAddScriptTagOptions { Content = script });
			}

			await page.GotoAsync("http://editor-test.local/admin/themes/edit/custom/file?path=_Layout.cshtml");
			await page.EvaluateAsync("() => sessionStorage.setItem('dasblog-editor:' + location.pathname + ':custom.css', 'other file')");
			await InitializeAsync();
			await page.EvaluateAsync("() => { document.querySelector('.CodeMirror').CodeMirror.scrollTo(0, 3000); window.scrollTo(0, 200); }");
			var before = await page.EvaluateAsync<double>("() => document.querySelector('.CodeMirror').CodeMirror.getScrollInfo().top");
			Assert.True(before > 1000);
			await page.RunAndWaitForNavigationAsync(() => page.EvaluateAsync("keyboard => { const form = document.querySelector('form'); if (keyboard) form.requestSubmit(); else document.getElementById('theme-file-save').click(); }", keyboardSave));
			await InitializeAsync();
			await page.WaitForFunctionAsync("() => document.querySelector('.CodeMirror').CodeMirror.getScrollInfo().top > 1000");
			var after = await page.EvaluateAsync<double>("() => document.querySelector('.CodeMirror').CodeMirror.getScrollInfo().top");
			Assert.InRange(after, before - 100, before + 100);
			Assert.InRange(await page.EvaluateAsync<double>("() => window.scrollY"), 190, 210);
			Assert.Null(await page.EvaluateAsync<string>("() => sessionStorage.getItem('dasblog-editor:' + location.pathname + ':_Layout.cshtml')"));
			Assert.Equal("other file", await page.EvaluateAsync<string>("() => sessionStorage.getItem('dasblog-editor:' + location.pathname + ':custom.css')"));
		}
	}
}
