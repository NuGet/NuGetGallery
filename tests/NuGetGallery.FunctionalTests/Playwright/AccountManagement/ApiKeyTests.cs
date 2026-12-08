// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using NuGetGallery.FunctionalTests.Helpers;
using Xunit;

namespace NuGetGallery.FunctionalTests.Playwright.AccountManagement
{
    [Collection(GalleryTestCollection.Definition)]
    public class ApiKeyTests : NuGetPageTest
    {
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
            await Page.GotoAsync(new Uri(galleryUri, "account/apikeys?forceApiKeys=true").AbsoluteUri);

            var antiForgeryToken = await Page.Locator("#AntiForgeryForm input[name='__RequestVerificationToken']").InputValueAsync();
            var generateUrl = new Uri(galleryUri, await Page.EvaluateAsync<string>("initialData.GenerateUrl"));
            var removeUrl = new Uri(galleryUri, await Page.EvaluateAsync<string>("initialData.RemoveUrl"));
            var pushScope = await Page.EvaluateAsync<string>("initialData.PackagePushScope");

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
                var requestedAt = DateTimeOffset.UtcNow;
                using var createContent = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = antiForgeryToken,
                    ["description"] = $"FunctionalTests.V4.{Guid.NewGuid():N}",
                    ["owner"] = GalleryConfiguration.Instance.Account.Name,
                    ["scopes"] = pushScope,
                    ["subjects"] = packageId,
                    ["expirationInDays"] = "1"
                });
                using var createResponse = await client.PostAsync(generateUrl, createContent);
                Assert.Equal(HttpStatusCode.OK, createResponse.StatusCode);

                using var document = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync());
                var credential = document.RootElement;
                credentialKey = credential.GetProperty("Key").GetInt32();
                Assert.True(credentialKey > 0);
                Assert.Equal("apikey.v4", credential.GetProperty("Type").GetString());

                var expires = credential.GetProperty("Expires").GetDateTimeOffset();
                Assert.InRange(expires, DateTimeOffset.UtcNow, requestedAt.AddDays(1).AddMinutes(1));
                var apiKey = credential.GetProperty("Value").GetString();
                Assert.False(string.IsNullOrWhiteSpace(apiKey));

                using var pushRequest = new HttpRequestMessage(HttpMethod.Put, UrlHelper.V2FeedPushSourceUrl);
                pushRequest.Content = new ByteArrayContent(await File.ReadAllBytesAsync(packagePath));
                pushRequest.Headers.Add(Constants.NuGetHeaderApiKey, apiKey);
                pushRequest.Headers.Add(Constants.NuGetHeaderProtocolVersion, Constants.NuGetProtocolVersion);
                using var pushResponse = await client.SendAsync(pushRequest);
                Assert.Equal(HttpStatusCode.Created, pushResponse.StatusCode);
            }
            finally
            {
                if (credentialKey > 0)
                {
                    using var removeContent = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["__RequestVerificationToken"] = antiForgeryToken,
                        ["credentialType"] = "apikey.v4",
                        ["credentialKey"] = credentialKey.ToString(CultureInfo.InvariantCulture)
                    });
                    using var removeResponse = await client.PostAsync(removeUrl, removeContent);
                    Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);

                    await Page.ReloadAsync();
                    Assert.True(await Page.EvaluateAsync<bool>(
                        "key => !initialData.ApiKeys.some(apiKey => apiKey.Key === key)",
                        credentialKey), "The test API key was not removed from the account.");
                }
            }
        }
    }
}