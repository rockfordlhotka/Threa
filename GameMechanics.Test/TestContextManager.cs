using System.Security.Claims;
using System.Security.Principal;
using Csla;
using Csla.Core;

namespace GameMechanics.Test;

/// <summary>
/// Keeps the CSLA principal and contexts on the test's service provider instead of the async
/// flow, so a test can sign in from a helper method or <c>[TestInitialize]</c> and still be
/// signed in for the rest of the test (an async flow drops what a callee set). Tests don't run
/// in parallel (<c>[assembly: DoNotParallelize]</c>), so one per provider is safe.
/// </summary>
public sealed class TestContextManager : IContextManager
{
    private IPrincipal _user = new ClaimsPrincipal(new ClaimsIdentity());
    private IContextDictionary? _localContext;
    private IContextDictionary? _clientContext;

    public bool IsValid => true;
    public bool IsStatefulContext => true;
    public ApplicationContext? ApplicationContext { get; set; }

    public IPrincipal GetUser() => _user;
    public void SetUser(IPrincipal principal) => _user = principal;
    public IContextDictionary? GetLocalContext() => _localContext;
    public void SetLocalContext(IContextDictionary? localContext) => _localContext = localContext;
    public IContextDictionary? GetClientContext(ApplicationContext.ExecutionLocations executionLocation) => _clientContext;
    public void SetClientContext(IContextDictionary? clientContext, ApplicationContext.ExecutionLocations executionLocation) =>
        _clientContext = clientContext;
}
