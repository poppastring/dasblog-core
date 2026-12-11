using DasBlog.Web.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DasBlog.Web.Controllers
{
	[Authorize]
	[NoIndex]
	public class MediaController : Controller
	{
		[HttpGet("/admin/media")]
		public IActionResult Index()
		{
			return View();
		}
	}
}
