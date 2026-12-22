using System.Linq;
using System.Text;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Services.ConfigFile;
using DasBlog.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace DasBlog.Web.Controllers
{
    [Route("site")]
    public class SiteController : DasBlogController
    {
		private readonly ISiteManager siteManager;
		private readonly IDasBlogSettings dasBlogSettings;
		private readonly IPostListViewModelService postLists;

		public SiteController(ISiteManager siteManager, IDasBlogSettings dasBlogSettings, IPostListViewModelService postLists)
		{
			this.siteManager = siteManager;
			this.dasBlogSettings = dasBlogSettings;
			this.postLists = postLists;
		}

		[Produces("text/xml")]
		[Route("")]
		[HttpGet("map")]
		public ActionResult Map()
		{
			var sitemap = siteManager.GetGoogleSiteMap();

			return Ok(sitemap);
		}

		[Produces("application/xml")]
		[Route("/sitemap.xml")]
		public ActionResult SitemapXml()
		{
			var sitemap = siteManager.GetGoogleSiteMap();

			return Ok(sitemap);
		}

		[Route("/robots.txt")]
		public ActionResult RobotsTxt()
		{
			var scheme = Request.Scheme;
			var host = Request.Host.ToUriComponent();
			var pathBase = Request.PathBase.HasValue ? Request.PathBase.ToUriComponent().TrimEnd('/') : string.Empty;
			var siteRoot = dasBlogSettings.SiteConfiguration.Root;
			var sitemapUrl = string.IsNullOrWhiteSpace(siteRoot)
				? $"{scheme}://{host}{pathBase}/sitemap.xml"
				: $"{siteRoot.TrimEnd('/')}/sitemap.xml";

			var sb = new StringBuilder();
			sb.Append("User-agent: *\r\n");
			sb.Append("Disallow: ").Append(pathBase).Append("/account/login\r\n");
			sb.Append("\r\n");
			sb.Append("Sitemap: ").Append(sitemapUrl).Append("\r\n");

			return Content(sb.ToString(), "text/plain", Encoding.UTF8);
		}

		[HttpGet("/.well-known/site.standard.publication")]
		[HttpGet("/.well-known/site.standard.publication/{*publicationPath}")]
		public ActionResult StandardSitePublication(string publicationPath = null)
		{
			if (!dasBlogSettings.SiteConfiguration.EnableStandardSitePublication)
			{
				return NotFound();
			}

			var uri = dasBlogSettings.MetaTags.StandardSitePublicationUri?.Trim();
			if (string.IsNullOrEmpty(uri))
			{
				return NotFound();
			}

			if (!MetaTags.IsValidPublicationUri(uri))
			{
				return StatusCode(StatusCodes.Status500InternalServerError, "The configured Standard.site publication AT URI is invalid.");
			}

			var expectedPath = GetPublicationPath();
			var requestedPath = string.IsNullOrWhiteSpace(publicationPath)
				? string.Empty
				: publicationPath.Trim().Trim('/');

			if (!string.Equals(requestedPath, expectedPath, System.StringComparison.Ordinal))
			{
				return NotFound();
			}

			return Content(uri, "text/plain", Encoding.UTF8);
		}

		private string GetPublicationPath()
		{
			var root = dasBlogSettings.SiteConfiguration.Root;
			if (!string.IsNullOrWhiteSpace(root) && System.Uri.TryCreate(root, System.UriKind.Absolute, out var rootUri))
			{
				return System.Uri.UnescapeDataString(rootUri.AbsolutePath).Trim('/');
			}

			return Request.PathBase.HasValue ? Request.PathBase.Value.Trim('/') : string.Empty;
		}

		[Produces("text/plain")]
		[HttpGet("microsummary")]
		public ActionResult MicroSummary()
		{
			var model = postLists.GetHomePage(Request.Headers["Accept-Language"], SiteCacheSettings());
			return Ok(model.Posts.FirstOrDefault()?.Title);
		}
	}
}
