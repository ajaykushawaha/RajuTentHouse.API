using Microsoft.AspNetCore.Authorization;

namespace RajuTentHouse.API.Security;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class RequirePermissionAttribute(string permission) : AuthorizeAttribute("Permission:" + permission) { }
