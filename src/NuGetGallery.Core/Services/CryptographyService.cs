// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the Apache License, Version 2.0. See License.txt in the project root for license information.

using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
#if NETFRAMEWORK
using System.Web;
#endif

namespace NuGetGallery
{
    public static class CryptographyService
    {
        public static string GenerateHash(
            Stream input,
            string hashAlgorithmId)
        {
            input.Position = 0;

            byte[] hashBytes;

            using (var hashAlgorithm = HashAlgorithm.Create(hashAlgorithmId))
            {
                hashBytes = hashAlgorithm.ComputeHash(input);
            }

            var hash = Convert.ToBase64String(hashBytes);
            return hash;
        }

        public static string GenerateToken()
        {
            var data = new byte[0x10];

            using (var crypto = new RNGCryptoServiceProvider())
            {
                crypto.GetBytes(data);

#if NETFRAMEWORK
                return HttpServerUtility.UrlTokenEncode(data);
#else
                return UrlTokenEncode(data);
#endif
            }
        }

#if !NETFRAMEWORK
        /// <summary>
        /// Equivalent to HttpServerUtility.UrlTokenEncode for non-Framework targets.
        /// </summary>
        internal static string UrlTokenEncode(byte[] data)
        {
            var base64 = Convert.ToBase64String(data);
            int paddingCount = 0;
            while (paddingCount < base64.Length && base64[base64.Length - 1 - paddingCount] == '=')
            {
                paddingCount++;
            }

            var result = base64
                .Substring(0, base64.Length - paddingCount)
                .Replace('+', '-')
                .Replace('/', '_');

            return result + paddingCount.ToString(CultureInfo.InvariantCulture);
        }
#endif
    }
}