using Microsoft.AspNetCore.Components;

namespace Threa.Services;

public class RenderModeProvider(ActiveCircuitState activeCircuitState)
{
    public RenderMode GetRenderMode(ComponentBase page)
    {
        // Everything renders on the server: interactive on a circuit, else static (streaming or not)
        RenderMode result = RenderMode.ServerStatic;
        if (activeCircuitState.CircuitExists)
            result = RenderMode.ServerInteractive;
        else if (page.GetType().GetCustomAttributes(typeof(StreamRenderingAttribute), true).Length > 0)
            result = RenderMode.ServerStaticStreaming;
        return result;
    }
}
