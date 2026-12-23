using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DasBlog.Web.Services;
using idunno.AtProto;
using idunno.AtProto.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace DasBlog.Web.Controllers
{
	[Authorize(Roles = "admin")]
	[NoIndex]
	public sealed class AtProtoController : Controller
	{
		private readonly AtProtoConnection connection;
		private readonly AtProtoFeedPublisher feedPublisher;
		private readonly ILogger<AtProtoController> logger;

		public AtProtoController(AtProtoConnection connection, AtProtoFeedPublisher feedPublisher, ILogger<AtProtoController> logger)
		{
			this.connection = connection;
			this.feedPublisher = feedPublisher;
			this.logger = logger;
		}

		[HttpPost("/admin/atproto/test-connection")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> TestConnection(CancellationToken cancellationToken)
		{
			try
			{
				var session = await connection.ConnectAsync(cancellationToken);
				TempData["SuccessMessage"] = "AT Protocol connection succeeded for " + session.Did + ".";
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or CredentialException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
			{
				logger.LogWarning("AT Protocol connection test failed ({ErrorType}).", exception.GetType().Name);
				TempData["ErrorMessage"] = "AT Protocol connection failed. Connect your Bluesky account again and check the logs.";
			}
			return RedirectToAction("Settings", "Admin");
		}

		[HttpPost("/admin/atproto/publish-feed")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> PublishFeed(CancellationToken cancellationToken)
		{
			try
			{
				var uri = await feedPublisher.PublishAsync(cancellationToken);
				TempData["SuccessMessage"] = "Bluesky feed declaration published: " + uri;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or CredentialException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
			{
				logger.LogWarning("Bluesky feed declaration failed ({ErrorType}).", exception.GetType().Name);
				TempData["ErrorMessage"] = "Could not publish the Bluesky feed declaration. Check the saved feed and account settings and logs.";
			}
			return RedirectToAction("Settings", "Admin");
		}

		[HttpPost("/admin/atproto/delete-feed")]
		[ValidateAntiForgeryToken]
		public async Task<IActionResult> DeleteFeed(CancellationToken cancellationToken)
		{
			try
			{
				var deleted = await feedPublisher.DeleteAsync(cancellationToken);
				TempData["SuccessMessage"] = deleted
					? "Bluesky feed deleted. Existing Bluesky posts were not deleted."
					: "No Bluesky feed declaration was found for the saved feed.";
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception exception) when (exception is HttpRequestException or OAuthException or AtProtoException or CredentialException or JsonException or ArgumentException or FormatException or InvalidOperationException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException)
			{
				logger.LogWarning("Bluesky feed deletion failed ({ErrorType}).", exception.GetType().Name);
				TempData["ErrorMessage"] = "Could not delete the Bluesky feed. Check the saved feed and account settings and logs; the feed may belong to a different service.";
			}
			return RedirectToAction("Settings", "Admin");
		}
	}
}
