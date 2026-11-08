namespace Xxsm.Desktop.ViewModels;

/// <summary>One hash shown in the editor's hash list.</summary>
/// <param name="Hash">The hash, lowercase.</param>
/// <param name="Kind">Which buffer or texture it is.</param>
public sealed record HashRowViewModel(string Hash, HashKind Kind)
{
    /// <summary>The kind as a label — <c>ib</c>, <c>position_vb</c>, <c>unknown</c>.</summary>
    public string KindText => Kind switch
    {
        HashKind.Ib => "ib",
        HashKind.PositionVb => "position_vb",
        HashKind.BlendVb => "blend_vb",
        HashKind.TexcoordVb => "texcoord_vb",
        HashKind.DrawVb => "draw_vb",
        HashKind.RootVs => "root_vs",
        HashKind.Texture => "texture",
        _ => "unknown",
    };
}

/// <summary>A character offered as somewhere to move mods to, or as a base character.</summary>
/// <param name="InternalName">The variant's id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="ModFilesName">The folder its mods live in, when a path must be named; otherwise null.</param>
public sealed record CharacterChoiceViewModel(
    string InternalName, string DisplayName, string? ModFilesName = null);

