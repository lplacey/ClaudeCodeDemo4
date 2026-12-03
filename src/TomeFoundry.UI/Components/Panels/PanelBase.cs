using Microsoft.AspNetCore.Components;
using TomeFoundry.UI.Workspace;

namespace TomeFoundry.UI.Components.Panels;

/// <summary>Base for panel content components. A panel renders the same whether it is docked or in its own window.</summary>
public abstract class PanelBase : ComponentBase
{
    [Parameter, EditorRequired]
    public PanelDescriptor Descriptor { get; set; } = default!;

    /// <summary>True when the panel is shown in its own window.</summary>
    [Parameter]
    public bool IsDetached { get; set; }
}
