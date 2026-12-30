using System;
using System.Net;
using DasBlog.Services.ActivityLogs;
using DasBlog.Services.AtProto;
using DasBlog.Tests.UnitTests.Controllers;
using Microsoft.Extensions.Logging;
using Xunit;

namespace DasBlog.Tests.UnitTests.Services
{
	public class EventLineParserTest
	{
		[Fact]
		[Trait("Category", "UnitTest")]
		public void Parse_OnValidInput_ReturnsSuccess()
		{
			IEventLineParser parser = new EventLineParser();
			(bool success, var _) = parser.Parse(
			  @"2018-07-18 14:38:08.591 +01:00 [Information] DasBlog.Web.Controllers.AccountController: SecuritySuccess :: myemail@myemail.com logged in successfully :: http://localhost:50432/Account/Login"
			  );
			Assert.True(success);
		}

		[Fact]
		public void LogFailure_AtprotoHttpFailure_AppearsInActivityWithoutSecrets()
		{
			var logger = new RegressionLogger<EventLineParserTest>();
			AtprotoDiagnostics.LogFailure(logger, "Bluesky feed publication failed", new AtprotoRequestException("create record", HttpStatusCode.BadRequest, "InvalidRequest"));
			var entry = Assert.Single(logger.Entries);
			Assert.Equal(LogLevel.Error, entry.Level);
			Assert.Null(entry.Exception);
			var line = "2026-12-30 03:44:24.739 +00:00 [Error] DasBlog.Web.Controllers.AtProtoController: " + entry.Message;
			var (success, activity) = new EventLineParser().Parse(line);
			Assert.True(success);
			Assert.Contains("create record, HTTP 400, InvalidRequest", activity.HtmlMessage);

			AtprotoDiagnostics.LogFailure(logger, "Bluesky authorization failed", new InvalidOperationException("secret-token"));
			Assert.DoesNotContain("secret-token", logger.Entries[1].Message);
		}

		[Fact]
		[Trait("Category", "UnitTest")]
		public void Parse_OnInvalidInput_ReturnsFailure()
		{
			IEventLineParser parser = new EventLineParser();
			(bool success, var _) = parser.Parse(
			  @"2018-07-18 09:10:08.388 +01:00 [Information] Microsoft.AspNetCore.Authorization.DefaultAuthorizationService: Authorization failed for user: (null)."
			  );
			Assert.False(success);
		}
	}
}
