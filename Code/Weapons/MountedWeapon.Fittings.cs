using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>
/// Fitting things to the weapon. Hold the weapon up with T, pick with the arrow keys, fit or remove with Enter.
/// What can be fitted, where it sits and what it looks like all come from the game's item scripts.
/// </summary>
public sealed partial class MountedWeapon
{
	/// <summary>What can be fitted, as "name|bone|model".</summary>
	[Property] public List<string> Accessories { get; set; } = new();
	[Property] public List<string> QuietFireSounds { get; set; } = new();

	/// <summary>Parts the weapon always carries, such as its magazine, as "name|bone|model".</summary>
	[Property] public List<string> BuiltIn { get; set; } = new();

	/// <summary>Names of what is fitted right now, separated by commas.</summary>
	[Sync] public string Fitted { get; set; } = "";

	bool _fitting;
	int _choice;
	TimeSince _sinceFitting;
	readonly Dictionary<string, GameObject> _shown = new();
	SpotLight _lamp;

	public bool IsFitting => _fitting;

	bool IsFitted( string name ) => Fitted.Split( ',' ).Contains( name );

	static string Bone( string entry ) => entry.Split( '|' )[1];
	static string NameOf( string entry ) => entry.Split( '|' )[0];
	static string ModelOf( string entry ) => entry.Split( '|' )[2];

	/// <summary>Whether something sits on the muzzle, which quiets the shot.</summary>
	bool Quiet => Accessories.Any( x => IsFitted( NameOf( x ) ) && Bone( x ).Contains( "silencer" ) );

	/// <summary>Whether a sight is fitted, and how far it zooms.</summary>
	float SightZoom
	{
		get
		{
			foreach ( var entry in Accessories )
			{
				if ( !IsFitted( NameOf( entry ) ) ) continue;
				string name = NameOf( entry ).ToLowerInvariant();
				if ( name.Contains( "sniper" ) ) return 6f;
				if ( name.Contains( "assault" ) ) return 3f;
				if ( name.Contains( "reflex" ) ) return 1.6f;
			}
			return 1.25f;
		}
	}

	bool HasLamp => Accessories.Any( x => IsFitted( NameOf( x ) ) && NameOf( x ).Contains( "LAM", StringComparison.OrdinalIgnoreCase ) );

	void Toggle( string entry )
	{
		string name = NameOf( entry );
		var fitted = Fitted.Split( ',', StringSplitOptions.RemoveEmptyEntries ).ToList();

		if ( !fitted.Remove( name ) )
		{
			// One thing per mounting point.
			foreach ( var other in Accessories )
				if ( Bone( other ) == Bone( entry ) ) fitted.Remove( NameOf( other ) );
			fitted.Add( name );
		}

		Fitted = string.Join( ",", fitted );
		Play( "mount://crysis/sounds/weapons/weapons_accessories/change_firemode_01.vsnd", 0.8f, 1f );
	}

	/// <summary>Raise the weapon to fit things to it, or lower it again.</summary>
	public void SetFitting( bool fitting )
	{
		if ( _fitting == fitting ) return;

		_fitting = fitting;
		_sinceFitting = 0;
		Animator?.Hold( fitting ? "modify_layer" : null );
		Animator?.Play( 2f, fitting ? "enter_modify" : "leave_modify" );
	}

	void UpdateFitting()
	{
		if ( !IsProxy && Owner.IsValid() && Accessories.Count > 0 )
		{
			if ( Input.Keyboard.Pressed( "t" ) && !IsReloading ) SetFitting( !_fitting );

			if ( _fitting )
			{
				if ( Input.Keyboard.Pressed( "up" ) ) _choice = (_choice + Accessories.Count - 1) % Accessories.Count;
				if ( Input.Keyboard.Pressed( "down" ) ) _choice = (_choice + 1) % Accessories.Count;
				if ( Input.Keyboard.Pressed( "enter" ) ) Toggle( Accessories[_choice] );
				DrawFittingList();
			}
		}

		UpdateAiming();
		ShowFitted();
	}

	bool _aiming;
	float _aim;
	float _baseFieldOfView;

	public bool IsAiming => _aiming;

	/// <summary>Which of the game's aiming poses fits what is on the weapon.</summary>
	string AimKind
	{
		get
		{
			foreach ( var entry in Accessories )
			{
				if ( !IsFitted( NameOf( entry ) ) ) continue;
				string name = NameOf( entry ).ToLowerInvariant();
				if ( name.Contains( "reflex" ) ) return "reflex";
				if ( name.Contains( "scope" ) ) return "scope";
			}

			return "ironsight";
		}
	}

	/// <summary>Holding the second attack button brings the weapon up to the eye, with the game's own animations.</summary>
	void UpdateAiming()
	{
		bool want = !IsProxy && Owner.IsValid() && Input.Down( "attack2" ) && !_fitting && !IsReloading;
		if ( want != _aiming )
		{
			_aiming = want;
			var animator = Animator;
			if ( animator.IsValid() )
			{
				string kind = AimKind;
				string rest = animator.FindWith( "idle", kind ) ?? animator.FindWith( "idle", "ironsight" );
				string move = animator.FindWith( want ? "zoom_in" : "zoom_out", kind ) ?? animator.FindWith( want ? "zoom_in" : "zoom_out", "ironsight" );
				animator.HoldNamed( want ? rest : null );
				animator.PlayNamed( 2f, move );
			}
		}

		_aim = _aim.LerpTo( _aiming ? 1f : 0f, Math.Min( 1f, Time.Delta * 10f ) );
	}

	/// <summary>Keeps a model on its bone for everything that is fitted, and removes the rest.</summary>
	void ShowFitted()
	{
		var renderer = ViewModel.IsValid() ? ViewModel.Components.Get<SkinnedModelRenderer>( FindMode.EverythingInSelfAndDescendants ) : null;

		foreach ( var entry in Accessories.Concat( BuiltIn ) )
		{
			string name = NameOf( entry );
			bool always = BuiltIn.Contains( entry );
			bool wanted = renderer.IsValid() && ( always || IsFitted( name ) );
			_shown.TryGetValue( name, out var shown );

			if ( !wanted )
			{
				if ( shown.IsValid() ) shown.Destroy();
				_shown.Remove( name );
				continue;
			}

			if ( !shown.IsValid() )
			{
				shown = new GameObject( true, "Fitted " + name );
				shown.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				shown.Tags.Add( "viewmodel" );
				var model = shown.AddComponent<ModelRenderer>();
				model.Model = Model.Load( ModelOf( entry ) );
				model.RenderOptions.Game = false;
				model.RenderOptions.Overlay = true;
				_shown[name] = shown;
			}

			if ( renderer.TryGetBoneTransform( Bone( entry ), out var bone ) )
			{
				shown.WorldPosition = bone.Position;

				// A magazine is handled during a reload, so it turns with its own bone.
				var own = always ? renderer.Model.Bones.GetBone( Bone( entry ) ) : null;
				if ( own is not null )
				{
					shown.WorldRotation = bone.Rotation * BindRotation( own ).Inverse;
					continue;
				}

				// The mounting bone says where; which way the part faces follows the body of the weapon it sits on,
				// since both were modelled facing the same way.
				var body = renderer.Model.Bones.GetBone( Bone( entry ) )?.Parent;
				if ( body is not null && renderer.TryGetBoneTransform( body.Name, out var bodyNow ) )
					shown.WorldRotation = bodyNow.Rotation * BindRotation( body ).Inverse;
				else
					shown.WorldRotation = renderer.WorldRotation;
			}
		}

		// A fitted lamp lights what the weapon points at.
		bool lamp = HasLamp && Owner.IsValid() && ViewModel.IsValid();
		if ( lamp && !_lamp.IsValid() )
		{
			var holder = new GameObject( true, "Weapon lamp" );
			holder.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			_lamp = holder.AddComponent<SpotLight>();
			_lamp.Radius = 900f;
			_lamp.ConeOuter = 28f;
			_lamp.ConeInner = 14f;
			_lamp.LightColor = new Color( 1f, 0.96f, 0.88f ) * 4f;
		}
		else if ( !lamp && _lamp.IsValid() )
		{
			_lamp.GameObject.Destroy();
			_lamp = null;
		}

		if ( _lamp.IsValid() && Scene.Camera.IsValid() )
		{
			_lamp.WorldPosition = Scene.Camera.WorldPosition + Scene.Camera.WorldRotation.Forward * 12f;
			_lamp.WorldRotation = Scene.Camera.WorldRotation;
		}
	}

	/// <summary>Which way a bone faces in the model's own pose.</summary>
	static Rotation BindRotation( BoneCollection.Bone bone )
	{
		var rotation = bone.LocalTransform.Rotation;
		for ( var parent = bone.Parent; parent is not null; parent = parent.Parent )
			rotation = parent.LocalTransform.Rotation * rotation;
		return rotation;
	}

	void ClearFitted()
	{
		foreach ( var shown in _shown.Values )
			if ( shown.IsValid() ) shown.Destroy();
		_shown.Clear();

		if ( _lamp.IsValid() ) _lamp.GameObject.Destroy();
		_lamp = null;
		_fitting = false;
	}

	/// <summary>The list of what can be fitted, beside the raised weapon.</summary>
	void DrawFittingList()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		float scale = Screen.Height / 1080f;
		float rowHeight = 34f * scale, width = 300f * scale;
		float left = Screen.Width * 0.5f - width - 120f * scale;
		float top = Screen.Height * 0.5f - Accessories.Count * rowHeight * 0.5f;
		float fade = Math.Min( 1f, _sinceFitting * 5f );

		using var painter = camera.BeginHud();
		painter.Opacity = fade;

		for ( int i = 0; i < Accessories.Count; i++ )
		{
			string name = NameOf( Accessories[i] );
			bool on = IsFitted( name ), chosen = i == _choice;
			var row = new Rect( left, top + i * rowHeight, width, rowHeight - 4f * scale );

			painter.Fill = Color.Black.WithAlpha( chosen ? 0.6f : 0.3f );
			painter.Rect( row, 3f * scale );

			painter.Fill = on ? new Color( 0.35f, 0.85f, 0.78f ) : Color.White.WithAlpha( 0.25f );
			painter.Rect( new Rect( row.Left + 8f * scale, row.Top + 8f * scale, 14f * scale, row.Height - 16f * scale ), 2f * scale );

			painter.TextStyle = TextStyle.Default with
			{
				FontSize = 16f * scale,
				Color = chosen ? Color.White : Color.White.WithAlpha( 0.65f ),
				Alignment = TextFlag.LeftCenter,
			};
			painter.Text( name, new Rect( row.Left + 32f * scale, row.Top, row.Width - 40f * scale, row.Height ) );
		}

		painter.TextStyle = TextStyle.Default with { FontSize = 13f * scale, Color = Color.White.WithAlpha( 0.5f ), Alignment = TextFlag.LeftTop };
		painter.Text( "↑ ↓  ·  Enter  ·  T", new Rect( left, top + Accessories.Count * rowHeight + 6f * scale, width, 24f * scale ) );
	}
}
