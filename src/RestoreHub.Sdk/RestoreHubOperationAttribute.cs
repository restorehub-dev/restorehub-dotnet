using System;

namespace RestoreHub.Sdk
{
    /// <summary>Marks a generated method with the HTTP operation it calls.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RestoreHubOperationAttribute : Attribute
    {
        /// <summary>Creates the attribute.</summary>
        public RestoreHubOperationAttribute(string method, string path) { Method = method; Path = path; }
        /// <summary>HTTP method.</summary>
        public string Method { get; }
        /// <summary>Path template from the OpenAPI spec.</summary>
        public string Path { get; }
    }
}

#if NETSTANDARD2_0
namespace System.Runtime.CompilerServices
{
    // Polyfill so `init` / records compile on netstandard2.0.
    internal static class IsExternalInit { }
}
#endif
