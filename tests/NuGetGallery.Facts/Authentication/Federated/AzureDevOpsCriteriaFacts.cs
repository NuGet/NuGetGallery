// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System.Text.Json;
using NuGetGallery.Services.Authentication;
using Xunit;

namespace NuGetGallery.Authentication.Federated
{
    public class AzureDevOpsCriteriaFacts
    {
        public class TheOrganizationIdProperty
        {
            [Theory]
            [InlineData("C436296B-7448-48D9-A9CF-4A28E92D4AFA")]
            [InlineData("c436296B-7448-48d9-A9cf-4a28e92d4afa")]
            [InlineData("  C436296B-7448-48D9-A9CF-4A28E92D4AFA  ")]
            [InlineData("c436296b-7448-48d9-a9cf-4a28e92d4afa")]
            public void NormalizesValidGuidToLowercase(string input)
            {
                var criteria = new AzureDevOpsCriteria { OrganizationId = input };

                Assert.Equal("c436296b-7448-48d9-a9cf-4a28e92d4afa", criteria.OrganizationId);
            }

            [Theory]
            [InlineData("my-org", "my-org")]
            [InlineData(" {C436296B-7448-48D9-A9CF-4A28E92D4AFA} ", "{C436296B-7448-48D9-A9CF-4A28E92D4AFA}")]
            [InlineData(null, "")]
            public void KeepsInvalidValuesTrimmedButOtherwiseUnchanged(string input, string expected)
            {
                var criteria = new AzureDevOpsCriteria { OrganizationId = input };

                Assert.Equal(expected, criteria.OrganizationId);
            }

            [Fact]
            public void PersistsNormalizedValue()
            {
                var criteria = new AzureDevOpsCriteria
                {
                    OrganizationId = "C436296B-7448-48D9-A9CF-4A28E92D4AFA",
                    PipelineId = "42",
                };

                var json = JsonSerializer.Serialize(criteria);

                Assert.Equal("""{"organizationId":"c436296b-7448-48d9-a9cf-4a28e92d4afa","pipelineId":"42"}""", json);
            }

            [Fact]
            public void NormalizesWhenReadingStoredUppercaseValue()
            {
                var criteria = JsonSerializer.Deserialize<AzureDevOpsCriteria>(
                    """{"organizationId":"C436296B-7448-48D9-A9CF-4A28E92D4AFA","pipelineId":"42"}""");

                Assert.Equal("c436296b-7448-48d9-a9cf-4a28e92d4afa", criteria.OrganizationId);
            }
        }
    }
}
