// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using NuGetGallery.Services.Authentication;
using Xunit;

namespace NuGetGallery.Authentication.Federated
{
    public class AzureDevOpsOrganizationResolverFacts
    {
        public class TheParseOrganizationIdMethod
        {
            [Fact]
            public void ReturnsGuidWithoutHostTypePrefix()
            {
                var json = """{"id":"79134c72-4a58-4b42-976c-04e7115f32bf","name":"core","locationUrl":"Ac436296b-7448-48d9-a9cf-4a28e92d4afa/"}""";

                var result = AzureDevOpsOrganizationResolver.ParseOrganizationId(json);

                Assert.Equal(new Guid("c436296b-7448-48d9-a9cf-4a28e92d4afa"), result);
            }

            [Theory]
            [InlineData("")]
            [InlineData("null")]
            [InlineData("""{"id":"79134c72-4a58-4b42-976c-04e7115f32bf","name":"core"}""")]
            [InlineData("""{"locationUrl":null}""")]
            [InlineData("""{"locationUrl":"A/"}""")]
            public void ReturnsNullWhenNoOrganizationIdPresent(string json)
            {
                Assert.Null(AzureDevOpsOrganizationResolver.ParseOrganizationId(json));
            }
        }

        public class TheIsValidOrganizationNameMethod
        {
            [Theory]
            [InlineData("contoso")]
            [InlineData("jupiter2010")]
            [InlineData("my-org")]
            [InlineData("a")]
            public void AcceptsValidNames(string name)
            {
                Assert.True(AzureDevOpsOrganizationResolver.IsValidOrganizationName(name));
            }

            [Theory]
            [InlineData(null)]
            [InlineData("")]
            [InlineData("  ")]
            [InlineData("-org")]
            [InlineData("org-")]
            [InlineData("my org")]
            [InlineData("org&accessMapping=x")]
            [InlineData("org/../x")]
            public void RejectsInvalidNames(string name)
            {
                Assert.False(AzureDevOpsOrganizationResolver.IsValidOrganizationName(name));
            }
        }
    }
}
