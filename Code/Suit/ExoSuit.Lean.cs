using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Suit;

/// <summary>
/// The suit's body bends to where its wearer looks, as the game bends its men: skeleton_male.chrparams'
/// AimIK_Definition lays the aim poses (combat_idleaimposes_rifle_01.caf, crouch_idleaimposes_rifle_01.caf) over
/// whatever the body is doing, the pelvis and spine turned by as much as the pose turns them from its middle one,
/// the neck and head as the pose has them. Looking down the upper body leans out over the legs, and the eye goes
/// with the head.
/// </summary>
public sealed partial class ExoSuit
{
	/// <summary>The aim poses' frames: five across (left to right), three down (up, level, down).</summary>
	public static int AimColumns = 5, AimLevelRow = 1, AimUpRow = 0, AimDownRow = 2;

	/// <summary>How far up or down the top and bottom rows of the aim poses look, in degrees.</summary>
	public static float AimRowPitch = 80f;

	/// <summary>The joints the game's aim bends, and whether it adds to what the body does (true) or sets them.</summary>
	static readonly (string Bone, bool Additive)[] AimJoints =
	{
		("Bip01 Pelvis", true),
		("Bip01 Spine", true),
		("Bip01 Spine1", true),
		("Bip01 Spine2", true),
		("Bip01 Spine3", true),
		("Bip01 Neck", false),
		("Bip01 Head", false),
	};

	SkinnedModelRenderer _aimLevel, _aimBent;
	string _aimSet;
	int _aimBentFrame = -1;
	Vector3 _leanOfHead;
	readonly Dictionary<int, Transform> _leaned = new();

	/// <summary>How far the bend moves the head this frame, in the body's space: where the eye goes with it.</summary>
	Vector3 HeadLean => _suitBody.IsValid() ? _leanOfHead : Vector3.Zero;

	void MakeAimHelpers()
	{
		_aimLevel = AimHelper( "Aim level" );
		_aimBent = AimHelper( "Aim bent" );
		_aimSet = null;
		_aimBentFrame = -1;
	}

	/// <summary>A copy of the body held still in one aim pose, never drawn: only its bones are read.</summary>
	SkinnedModelRenderer AimHelper( string name )
	{
		var holder = new GameObject( _suitBody, true, name );
		holder.Flags |= GameObjectFlags.NotNetworked;
		var helper = holder.AddComponent<SkinnedModelRenderer>();
		helper.Model = _suitBodyRenderer.Model;
		helper.UseAnimGraph = false;
		helper.RenderType = ModelRenderer.ShadowRenderType.Off;
		helper.RenderOptions.Game = false;
		helper.RenderOptions.Overlay = false;
		helper.PlaybackRate = 0f;
		return helper;
	}

	static void HoldFrame( SkinnedModelRenderer helper, string set, int frame )
	{
		if ( helper.Sequence.Name != set )
		{
			helper.Sequence.Name = set;
			helper.Sequence.Looping = false;
		}
		helper.PlaybackRate = 0f;
		helper.Sequence.Time = frame / 30f;
	}

	/// <summary>Bend the body to the look. Run after it is animated and before it is drawn.</summary>
	void LeanWithLook()
	{
		var body = _suitBodyRenderer;
		if ( !body.IsValid() || !_aimLevel.IsValid() || !_aimBent.IsValid() || !_player.IsValid() ) return;
		var model = body.Model;
		if ( model is null ) return;

		bool crouched = _player.IsDucking && _suitAnimator.IsValid() && _suitAnimator.Has( "crouch_aimposes" );
		string set = crouched ? "crouch_aimposes" : "aimposes";
		if ( _suitAnimator.IsValid() && !_suitAnimator.Has( set ) ) return;

		// Down is the positive pitch: the bottom row; up the top one. The middle column looks straight ahead.
		float pitch = _player.EyeAngles.pitch;
		float weight = Math.Clamp( MathF.Abs( pitch ) / AimRowPitch, 0f, 1f );
		int column = AimColumns / 2;
		int level = AimLevelRow * AimColumns + column;
		int bent = ( pitch >= 0f ? AimDownRow : AimUpRow ) * AimColumns + column;

		if ( _aimSet != set )
		{
			_aimSet = set;
			HoldFrame( _aimLevel, set, level );
			_aimBentFrame = -1;
		}
		if ( _aimBentFrame != bent )
		{
			_aimBentFrame = bent;
			HoldFrame( _aimBent, set, bent );
		}

		var toModel = body.WorldTransform;
		_leaned.Clear();
		Vector3 headBefore = default, headAfter = default;
		bool under = false;

		foreach ( var bone in model.Bones.AllBones )
		{
			// Everything from the pelvis down its children: what the bend moves.
			var parent = bone.Parent;
			bool moved = bone.Name.Equals( "Bip01 Pelvis", StringComparison.OrdinalIgnoreCase ) || ( parent is not null && _leaned.ContainsKey( parent.Index ) );
			if ( !moved ) continue;
			under = true;

			var b = bone;
			if ( !body.TryGetBoneTransformAnimation( ref b, out var animated ) ) continue;
			Transform parentAnimated = default, parentLeaned = default;
			bool hasParent = false;
			if ( parent is not null )
			{
				var p = parent;
				hasParent = body.TryGetBoneTransformAnimation( ref p, out parentAnimated );
				if ( hasParent && !_leaned.TryGetValue( parent.Index, out parentLeaned ) ) parentLeaned = parentAnimated;
			}

			var local = hasParent ? parentAnimated.ToLocal( animated ) : animated;
			int joint = Array.FindIndex( AimJoints, x => x.Bone.Equals( bone.Name, StringComparison.OrdinalIgnoreCase ) );
			if ( joint >= 0 && weight > 0f && PoseLocal( _aimLevel, bone, out var levelLocal ) && PoseLocal( _aimBent, bone, out var bentLocal ) )
			{
				if ( AimJoints[joint].Additive )
					local = local.WithRotation( local.Rotation * Rotation.Slerp( Rotation.Identity, levelLocal.Rotation.Inverse * bentLocal.Rotation, weight ) );
				else
					local = local.WithRotation( Rotation.Slerp( local.Rotation, bentLocal.Rotation, weight ) );
			}

			var leaned = hasParent ? parentLeaned.ToWorld( local ) : local;

			// The legs stay planted where they are animated, as the game's feet lock keeps them
			// (skeleton_male.chrparams, FeetLock_Definition): only the spine takes the pelvis' turn.
			if ( parent is not null && parent.Name.Equals( "Bip01 Pelvis", StringComparison.OrdinalIgnoreCase )
				&& !bone.Name.Equals( "Bip01 Spine", StringComparison.OrdinalIgnoreCase ) )
				leaned = animated;
			_leaned[bone.Index] = leaned;
			body.SetBoneTransform( ref b, toModel.ToLocal( leaned ) );

			if ( bone.Name.Equals( "Bip01 Head", StringComparison.OrdinalIgnoreCase ) )
			{
				headBefore = animated.Position;
				headAfter = leaned.Position;
			}
		}

		var lean = under ? toModel.Rotation.Inverse * ( headAfter - headBefore ) : Vector3.Zero;
		_leanOfHead = _leanOfHead.LerpTo( lean, MathF.Min( 1f, Time.Delta * 20f ) );
	}

	/// <summary>A bone's place against its parent's in an aim helper's pose.</summary>
	static bool PoseLocal( SkinnedModelRenderer helper, BoneCollection.Bone bone, out Transform local )
	{
		local = default;
		var b = bone;
		if ( !helper.TryGetBoneTransformAnimation( ref b, out var world ) ) return false;
		var parent = bone.Parent;
		if ( parent is null ) { local = world; return true; }
		if ( !helper.TryGetBoneTransformAnimation( ref parent, out var parentWorld ) ) return false;
		local = parentWorld.ToLocal( world );
		return true;
	}
}
