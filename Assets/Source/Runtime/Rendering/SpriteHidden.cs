using Unity.Entities;

namespace LunarDeploy.Rendering
{
    /// <summary>Enabled = the sprite is skipped this frame. Toggled, never added or removed, so blinking costs no structural change.</summary>
    public struct SpriteHidden : IComponentData, IEnableableComponent
    {
    }
}
