// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Globalization;
using System.Text.Json.Serialization;

namespace NuGetGallery.Services.Authentication
{
    public class AzureDevOpsCriteria
    {
        private string _organizationId = string.Empty;
        private string _pipelineId = string.Empty;

        [JsonPropertyName("organizationId")]
        public string OrganizationId
        {
            get => _organizationId;
            set => _organizationId = NormalizeOrganizationId(value);
        }

        [JsonPropertyName("pipelineId")]
        public string PipelineId
        {
            get => _pipelineId;
            set => _pipelineId = value?.Trim() ?? string.Empty;
        }

        /// <summary>
        /// Token claims are compared ordinally against the stored value, and Azure DevOps issues the
        /// organization ID in lowercase "D" format. Normalize valid GUIDs to that form so that an
        /// uppercase (but otherwise correct) GUID still matches. Invalid values are kept as entered
        /// (trimmed) so validation can report them.
        /// </summary>
        private static string NormalizeOrganizationId(string value)
        {
            var trimmed = value?.Trim() ?? string.Empty;
            return Guid.TryParseExact(trimmed, "D", out var guid)
                ? guid.ToString("D")
                : trimmed;
        }

        public bool IsValid(out string error)
        {
            error = "";

            var isValidOrganizationId = Guid.TryParse(OrganizationId, out _);
            var isValidPipelineId = int.TryParse(PipelineId, NumberStyles.None, CultureInfo.InvariantCulture, out var pipelineId)
                && pipelineId > 0;
            if (!isValidOrganizationId && !isValidPipelineId)
            {
                error = "The organization ID and pipeline ID are invalid.";
            }
            else if (!isValidOrganizationId)
            {
                error = "The organization ID is invalid.";
            }
            else if (!isValidPipelineId)
            {
                error = "The pipeline ID is invalid.";
            }

            return string.IsNullOrEmpty(error);
        }
    }
}
