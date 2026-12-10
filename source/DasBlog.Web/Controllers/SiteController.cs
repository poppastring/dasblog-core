using System.Linq;
using System.Text;
using DasBlog.Managers.Interfaces;
using DasBlog.Services;
using DasBlog.Web.Services;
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

		[Produces("text/plain")]
		[HttpGet("microsummary")]
		public ActionResult MicroSummary()
		{
			var model = postLists.GetHomePage(Request.Headers["Accept-Language"], SiteCacheSettings());
			return Ok(model.Posts.FirstOrDefault()?.Title);
		}
	}
}
