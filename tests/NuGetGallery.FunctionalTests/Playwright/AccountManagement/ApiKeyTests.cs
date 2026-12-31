// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NuGetGallery.FunctionalTests.Helpers;
using Xunit;
using Xunit.Abstractions;
using IRequest = Microsoft.Playwright.IRequest;
using WaitForSelectorState = Microsoft.Playwright.WaitForSelectorState;
using WaitUntilState = Microsoft.Playwright.WaitUntilState;

namespace NuGetGallery.FunctionalTests.Playwright.AccountManagement
{
    [Collection(GalleryTestCollection.Definition)]
    public class ApiKeyTests : NuGetPageTest
    {
        private const string PackagePushScope = "package:push";

        private readonly ITestOutputHelper _output;

        public ApiKeyTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        [Priority(0)]
        [Category("P0Tests")]
        [Category("PlaywrightTests")]
        public async Task NewlyIssuedV4ApiKeyCanPushPackage()
        {
            var packageId = UploadHelper.GetUniquePackageId();
            var packagePath = await new PackageCreationHelper().CreatePackage(packageId, "1.0.0");
            var galleryUri = new Uri(UrlHelper.BaseUrl);

            await SignInAsync();
            var antiForgeryToken = await LoadAntiForgeryTokenAsync(galleryUri);
            var generateUrl = new Uri(galleryUri, "/account/GenerateApiKey");
            var removeUrl = new Uri(galleryUri, "/account/RemoveCredential");

            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            foreach (var cookie in await Context.CookiesAsync(new[] { galleryUri.AbsoluteUri }))
            {
                handler.CookieContainer.Add(galleryUri, new Cookie(cookie.Name, cookie.Value, cookie.Path)
                {
                    HttpOnly = cookie.HttpOnly,
                    Secure = cookie.Secure
                });
            }

            using var client = new HttpClient(handler);
            var credentialKey = 0;
            try
            {
                using var createContent = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = antiForgeryToken,
                    ["description"] = $"FunctionalTests.V4.{Guid.NewGuid():N}",
                    ["owner"] = GalleryConfiguration.Instance.Account.Name,
                    ["scopes"] = PackagePushScope,
                    ["subjects"] = packageId,
                    ["expirationInDays"] = "1"
                });
                using var createResponse = await client.PostAsync(generateUrl, createContent);
                var responseReceivedAt = DateTimeOffset.UtcNow;
                Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);

                using var document = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
                var credential = document.RootElement;
                credentialKey = credential.GetProperty("Key").GetInt32();
                Assert.True(credentialKey > 0);
                Assert.Equal("apikey.v4", credential.GetProperty("Type").GetString());

                var expires = credential.GetProperty("Expires").GetDateTimeOffset();
                Assert.InRange(expires, responseReceivedAt, responseReceivedAt.AddDays(1).AddMinutes(5));
                var apiKey = credential.GetProperty("Value").GetString();
                Assert.False(string.IsNullOrWhiteSpace(apiKey));

                using var pushRequest = new HttpRequestMessage(HttpMethod.Put, UrlHelper.V2FeedPushSourceUrl);
                pushRequest.Content = new ByteArrayContent(await File.ReadAllBytesAsync(packagePath));
                pushRequest.Headers.Add(Constants.NuGetHeaderApiKey, apiKey);
                pushRequest.Headers.Add(Constants.NuGetHeaderProtocolVersion, Constants.NuGetProtocolVersion);
                using var pushHandler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
                using var pushClient = new HttpClient(pushHandler);
                using var pushResponse = await pushClient.SendAsync(pushRequest);
                Assert.Equal(HttpStatusCode.Created, pushResponse.StatusCode);
            }
            finally
            {
                if (credentialKey > 0)
                {
                    using var removeContent = CreateRemoveCredentialContent(antiForgeryToken, credentialKey);
                    using var removeResponse = await client.PostAsync(removeUrl, removeContent);
                    Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);

                    using var verifyRemovedContent = CreateRemoveCredentialContent(antiForgeryToken, credentialKey);
                    using var verifyRemovedResponse = await client.PostAsync(removeUrl, verifyRemovedContent);
                    Assert.Equal(HttpStatusCode.NotFound, verifyRemovedResponse.StatusCode);
                }
            }
        }

        private static FormUrlEncodedContent CreateRemoveCredentialContent(string antiForgeryToken, int credentialKey)
        {
            return new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = antiForgeryToken,
                ["credentialType"] = "apikey.v4",
                ["credentialKey"] = credentialKey.ToString(CultureInfo.InvariantCulture)
            });
        }

        private async Task<string> LoadAntiForgeryTokenAsync(Uri galleryUri)
        {
            var stopwatch = Stopwatch.StartNew();
            var pending = new ConcurrentDictionary<IRequest, (string Resource, long StartedAt)>();
            var failures = new ConcurrentQueue<string>();
            var timings = new ConcurrentDictionary<string, long>();
            var stage = "navigation";

            string DescribeRequest(IRequest request)
            {
                var target = Uri.TryCreate(request.Url, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
                    ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
                    : "[non-HTTP resource]";
                return $"{request.Method} {request.ResourceType} {target}";
            }

            void OnRequest(object sender, IRequest request)
            {
                pending[request] = (DescribeRequest(request), stopwatch.ElapsedMilliseconds);
            }

            void OnRequestFinished(object sender, IRequest request)
            {
                pending.TryRemove(request, out _);
            }

            void OnRequestFailed(object sender, IRequest request)
            {
                pending.TryRemove(request, out _);
                if (failures.Count < 20)
                {
                    failures.Enqueue($"{stopwatch.ElapsedMilliseconds} ms: request failed: {DescribeRequest(request)}");
                }
            }

            void OnResponse(object sender, Microsoft.Playwright.IResponse response)
            {
                if (response.Status >= 400 && failures.Count < 20)
                {
                    failures.Enqueue($"{stopwatch.ElapsedMilliseconds} ms: HTTP {response.Status}: {DescribeRequest(response.Request)}");
                }
            }

            void OnDomContentLoaded(object sender, Microsoft.Playwright.IPage page)
            {
                timings["DOMContentLoaded"] = stopwatch.ElapsedMilliseconds;
            }

            void OnLoad(object sender, Microsoft.Playwright.IPage page)
            {
                timings["load"] = stopwatch.ElapsedMilliseconds;
            }

            Page.Request += OnRequest;
            Page.RequestFinished += OnRequestFinished;
            Page.RequestFailed += OnRequestFailed;
            Page.Response += OnResponse;
            Page.DOMContentLoaded += OnDomContentLoaded;
            Page.Load += OnLoad;
            try
            {
                await Page.GotoAsync(new Uri(galleryUri, "account").AbsoluteUri,
                    new() { WaitUntil = WaitUntilState.DOMContentLoaded });

                stage = "anti-forgery token readiness";
                var antiForgeryToken = Page.Locator("#AntiForgeryForm input[name='__RequestVerificationToken']");
                await antiForgeryToken.WaitForAsync(
                    new() { State = WaitForSelectorState.Attached });
                return await antiForgeryToken.InputValueAsync();
            }
            catch
            {
                _output.WriteLine("Account page {0} failed during {1} after {2} ms; DOMContentLoaded={3}; load={4}; pending={5}.",
                    "navigation", stage, stopwatch.ElapsedMilliseconds,
                    timings.TryGetValue("DOMContentLoaded", out var domReadyAt) ? $"{domReadyAt} ms" : "not observed",
                    timings.TryGetValue("load", out var loadAt) ? $"{loadAt} ms" : "not observed", pending.Count);
                foreach (var request in pending.Values.OrderBy(request => request.StartedAt).Take(20))
                {
                    _output.WriteLine("Pending for {0} ms: {1}", stopwatch.ElapsedMilliseconds - request.StartedAt, request.Resource);
                }

                foreach (var failure in failures)
                {
                    _output.WriteLine(failure);
                }

                throw;
            }
            finally
            {
                Page.Request -= OnRequest;
                Page.RequestFinished -= OnRequestFinished;
                Page.RequestFailed -= OnRequestFailed;
                Page.Response -= OnResponse;
                Page.DOMContentLoaded -= OnDomContentLoaded;
                Page.Load -= OnLoad;
            }
        }
    }
}