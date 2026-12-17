using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>A part held on a bone of an animated model: it keeps its place on the bone as the bone moves.</summary>
[Title( "Bone Rider" ), Category( "Crysis Mount" ), Icon( "link" )]
public sealed class BoneRider : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public string Bone { get; set; }

	/// <summary>Where the part sits relative to the bone.</summary>
	[Property] public global::Transform Offset { get; set; } = global::Transform.Zero;

	protected override void OnPreRender()
	{
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( Bone ) ) return;
		if ( Renderer.TryGetBoneTransform( Bone, out var bone ) ) WorldTransform = bone.ToWorld( Offset );
	}
}
