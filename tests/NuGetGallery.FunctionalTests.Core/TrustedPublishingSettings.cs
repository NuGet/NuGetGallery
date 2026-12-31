// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

namespace NuGetGallery.FunctionalTests
{
    public sealed class TrustedPublishingSettings
    {
        public string Environment { get; set; }
        public string Audience { get; set; }
        public string[] AllowedGalleryHosts { get; set; }

        public PublishingIdentitySettings Account { get; set; }
        public PublishingIdentitySettings AdminOrganization { get; set; }
        public PublishingIdentitySettings CollaboratorOrganization { get; set; }
        public PublishingIdentitySettings AccountPush { get; set; }
        public PublishingIdentitySettings AccountPushVersion { get; set; }
        public PublishingIdentitySettings AccountUnlist { get; set; }

        public sealed class PublishingIdentitySettings
        {
            public string ManagedIdentityClientId { get; set; }
            public string PolicyUsername { get; set; }
        }
    }
}