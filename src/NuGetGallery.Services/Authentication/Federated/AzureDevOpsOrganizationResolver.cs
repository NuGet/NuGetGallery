// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

#nullable enable

namespace NuGetGallery.Services.Authentication
{
    public interface IAzureDevOpsOrganizationResolver
    {
        /// <summary>
        /// Resolves an Azure DevOps organization name (e.g. "contoso") to its organization ID (GUID).
        /// Returns null if the organization does not exist.
        /// </summary>
        Task<Guid?> GetOrganizationIdAsync(string organizationName);
    }

    public class AzureDevOpsOrganizationResolver : IAzureDevOpsOrganizationResolver
    {
        /// <summary>
        /// The ID of the Azure DevOps "core" resource area. Asking where this area lives for a given
        /// organization (using the host GUID access mapping) returns the organization's host ID.
        /// </summary>
        private const string CoreResourceAreaId = "79134c72-4a58-4b42-976c-04e7115f32bf";

        // Azure DevOps organization names: letters, digits and hyphens, starting and ending with a letter or digit.
        private static readonly Regex OrganizationNameRegex = new Regex(
            "^[A-Za-z0-9](?:[A-Za-z0-9-]{0,48}[A-Za-z0-9])?$",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        private static readonly Regex GuidRegex = new Regex(
            "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        private readonly HttpClient _httpClient;

        public AzureDevOpsOrganizationResolver(HttpClient httpClient)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        public static bool IsValidOrganizationName(string? organizationName)
        {
            return !string.IsNullOrWhiteSpace(organizationName)
                && OrganizationNameRegex.IsMatch(organizationName!.Trim());
        }

        public async Task<Guid?> GetOrganizationIdAsync(string organizationName)
        {
            if (!IsValidOrganizationName(organizationName))
            {
                throw new ArgumentException("The organization name is not valid.", nameof(organizationName));
            }

            var url = "https://vssps.dev.azure.com/_apis/resourceAreas/" + CoreResourceAreaId
                + "?accountName=" + Uri.EscapeDataString(organizationName.Trim())
                + "&accessMapping=HostGuidAccessMapping&api-version=7.1-preview.1";

            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.Accept.ParseAdd("application/json");

                using (var response = await _httpClient.SendAsync(request))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return null;
                    }

                    response.EnsureSuccessStatusCode();

                    var json = await response.Content.ReadAsStringAsync();
                    return ParseOrganizationId(json);
                }
            }
        }

        /// <summary>
        /// Extracts the organization ID from the resource area response. The "locationUrl" looks like
        /// "A41bf5486-7392-4b7a-a7e3-a735c767e3b3/": a host type prefix, the GUID, and a trailing slash.
        /// </summary>
        public static Guid? ParseOrganizationId(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            using (var document = JsonDocument.Parse(json))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object
                    || !document.RootElement.TryGetProperty("locationUrl", out var locationUrl)
                    || locationUrl.ValueKind != JsonValueKind.String)
                {
                    return null;
                }

                var match = GuidRegex.Match(locationUrl.GetString() ?? string.Empty);
                if (match.Success && Guid.TryParse(match.Value, out var organizationId))
                {
                    return organizationId;
                }

                return null;
            }
        }
    }
}
