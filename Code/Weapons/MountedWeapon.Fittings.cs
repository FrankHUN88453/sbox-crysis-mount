using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Rendering;
using CrysisMount.Formats;
using CrysisMount.Hud;

namespace CrysisMount.Weapons;

/// <summary>
/// Fitting things to the weapon. Hold the weapon up with T, pick with the arrow keys, fit or remove with Enter.
/// What can be fitted, where it sits and what it looks like all come from the game's item scripts.
/// </summary>
public sealed partial class MountedWeapon
{
	/// <summary>What can be fitted, as "name|attachment|model|bone": the game's name for where it goes, and the bone that is on.</summary>
	[Property] public List<string> Accessories { get; set; } = new();

	/// <summary>The game's zoom modes for the weapon, as "accessory|zoom stages|near view angle|model at the eye|scope offset".</summary>
	[Property] public List<string> Sights { get; set; } = new();

	/// <summary>The zoom mode in use: the one a fitted accessory brings, else the weapon's own.</summary>
	(string Accessory, float[] Stages, float Near, string Eye, Vector3? Offset, string Mask, float Blur)? Sight
	{
		get
		{
			string[] own = null;
			foreach ( var entry in Sights )
			{
				var parts = entry.Split( '|' );
				if ( parts.Length < 4 ) continue;
				if ( parts[0].Length == 0 ) { own ??= parts; continue; }
				if ( IsFitted( parts[0] ) ) return Make( parts );
			}
			return own is null ? null : Make( own );

			static float Number( string text, float fallback ) =>
				float.TryParse( text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f ) ? f : fallback;

			static (string, float[], float, string, Vector3?, string, float) Make( string[] parts )
			{
				var offset = parts.Length > 4 ? parts[4].Split( ',' ) : Array.Empty<string>();
				Vector3? at = offset.Length == 3 ? new Vector3( Number( offset[0], 0f ), Number( offset[1], 0f ), Number( offset[2], 0f ) ) : null;
				string mask = parts.Length > 6 ? parts[5] : "";
				float blur = parts.Length > 6 ? Number( parts[6], 0f ) : 0f;
				return (parts[0], parts[1].Split( ',' ).Select( x => Number( x, 1f ) ).ToArray(), Number( parts[2], 0f ), parts[3], at, mask, blur);
			}
		}
	}
	[Property] public List<string> QuietFireSounds { get; set; } = new();

	/// <summary>Parts the weapon always carries, such as its magazine, as "name|attachment|model|bone".</summary>
	[Property] public List<string> BuiltIn { get; set; } = new();

	/// <summary>Names of what is fitted right now, separated by commas.</summary>
	[Sync] public string Fitted { get; set; } = "";

	bool _fitting;
	TimeSince _sinceFitting;
	readonly Dictionary<string, GameObject> _shown = new();
	readonly Dictionary<string, Rotation> _seats = new();
	RealTimeSince _sinceShown;
	SpotLight _lamp;

	public bool IsFitting => _fitting;

	bool IsFitted( string name ) => Fitted.Split( ',' ).Contains( name );

	static string Bone( string entry ) => entry.Split( '|' )[1];
	static string NameOf( string entry ) => entry.Split( '|' )[0];
	static string ModelOf( string entry ) => entry.Split( '|' )[2];

	/// <summary>The bone of the weapon's model a part sits on.</summary>
	static string JointOf( string entry )
	{
		var parts = entry.Split( '|' );
		return parts.Length > 3 ? parts[3] : parts[1];
	}

	/// <summary>Whether something sits on the muzzle, which quiets the shot.</summary>
	bool Quiet => Accessories.Any( x => IsFitted( NameOf( x ) ) && Bone( x ).Contains( "silencer" ) );

	/// <summary>The zoom stage the sight is at, as the mouse wheel steps it while looking through; and the stage the view is on its way to it at.</summary>
	int _stage;
	float _stageShown;

	/// <summary>How far the sight in use zooms: the game's zoom stage it is at, eased from one stage to the next.</summary>
	float SightZoom
	{
		get
		{
			if ( Sight is { } sight && sight.Stages.Length > 0 )
			{
				float at = Math.Clamp( _stageShown, 0f, sight.Stages.Length - 1 );
				int low = (int)MathF.Floor( at ), high = Math.Min( low + 1, sight.Stages.Length - 1 );
				return Math.Max( 1f, sight.Stages[low] + ( sight.Stages[high] - sight.Stages[low] ) * ( at - low ) );
			}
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
				Mouse.Visibility = MouseVisibility.Visible;
				_pointerShown = true;

				UpdateFittingScreen();
			}
			else if ( _pointerShown )
			{
				_pointerShown = false;
				Mouse.Visibility = MouseVisibility.Auto;
				CloseFittingScreen();
			}
		}

		UpdateAiming();
		ShowFitted();
	}

	/// <summary>For trying things out without a hand on the mouse: keeps the weapon raised to the eye.</summary>
	public static bool HoldAim { get; set; }

	bool _aiming;
	float _aim;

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
		bool want = !IsProxy && Owner.IsValid() && ( Input.Down( "attack2" ) || HoldAim ) && !_fitting && !IsReloading;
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

				// A reload takes the weapon down from the eye by itself: lowering it as well would play over the reload.
				if ( !IsReloading ) animator.PlayNamed( 2f, move );
			}
		}

		_aim = _aim.LerpTo( _aiming ? 1f : 0f, Math.Min( 1f, Time.Delta * 10f ) );
		LookThroughScope();
	}

	bool _through;
	static readonly Dictionary<string, Hud.MovieScreen> _scopeScreens = new();
	static RealTimeSince _scopeTried = 100f;
	static readonly Dictionary<string, Vector2> _scopeMiddle = new();

	/// <summary>The scope fitted, if one is: the game keeps a view through each kind in a file of its own.</summary>
	string ScopeFile
	{
		get
		{
			foreach ( var entry in Accessories )
			{
				string name = NameOf( entry ).ToLowerInvariant();
				if ( !IsFitted( NameOf( entry ) ) || !name.Contains( "scope" ) ) continue;
				return name.Contains( "sniper" ) ? "libs/ui/hud_scopesniper.gfx" : "libs/ui/hud_scopeassault.gfx";
			}

			// A weapon's own scope with a model for the eye, as the launcher's: the game shows it in the sniper's
			// movie, which keeps a crosshair for the launcher.
			if ( Sight is { Accessory.Length: 0, Near: > 0f } own && own.Eye.Length > 0 ) return "libs/ui/hud_scopesniper.gfx";
			return null;
		}
	}

	/// <summary>
	/// With the eye at a scope the weapon is put out of sight and the view through the scope is shown, out of
	/// the installed game's own file for that scope. Without such a file the weapon simply stays in view.
	/// </summary>
	void LookThroughScope()
	{
		string file = !IsProxy && _aim > 0.85f ? ScopeFile : null;
		Hud.MovieScreen screen = null;
		if ( file is not null && !_scopeScreens.TryGetValue( file, out screen ) && _scopeTried > 5f )
		{
			_scopeTried = 0f;
			screen = Hud.MovieScreen.Open( file );
			if ( screen is not null )
			{
				screen.Still = true;
				_scopeScreens[file] = screen;
			}
		}
		if ( screen is not null )
		{
			// The movie keeps the launcher's crosshair beside the rifle's; the game's script shows only the one
			// for the weapon in hand.
			bool launcher = GameObject.Name.Contains( "law", StringComparison.OrdinalIgnoreCase );
			foreach ( var (name, hide) in new[] { ("CrossHairLAW", !launcher), ("CrossHairSniper", launcher) } )
				foreach ( var item in screen.Root.FindAll( name ) )
					if ( item.Hidden != hide ) { item.Hidden = hide; screen.Touch(); }
		}

		bool through = screen is not null && Scene.Camera.IsValid();
		var sight = Sight;
		StepZoom( through, sight?.Stages, screen );
		var scopePart = sight is { } s && s.Accessory.Length > 0 && _shown.TryGetValue( s.Accessory, out var part ) && part.IsValid() ? part : null;
		// A weapon's own scope has no part of its own to stand in for: its model for the eye is shown by itself.
		if ( scopePart is null && sight is { Accessory.Length: 0, Near: > 0f } ownSight && ownSight.Eye.Length > 0 ) scopePart = OwnEye( ownSight.Eye, through );
		else if ( _ownEye.IsValid() ) _ownEye.Enabled = false;
		if ( through != _through && ViewModel.IsValid() )
		{
			_through = through;
			if ( !through ) RestoreScopeLayer();
			// Faded out rather than switched off: the weapon's animations still have to run behind the scope. The
			// scope itself stays, drawn as the game draws it at the eye (see PlaceViewModel), and where the game has
			// a model of its own for the eye that is shown in the scope's place.
			foreach ( var shown in ViewModel.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) )
			{
				bool keep = through && scopePart is not null && sight.Value.Near > 0f && shown.GameObject == scopePart;
				shown.Tint = through && !keep ? Color.White.WithAlpha( 0f ) : Color.White;
			}
			if ( scopePart?.Components.Get<ModelRenderer>() is { } scopeModel && sight is { } at )
			{
				string want = through && at.Eye.Length > 0 ? at.Eye : Accessories.Where( x => NameOf( x ) == at.Accessory ).Select( ModelOf ).FirstOrDefault();
				if ( want is not null && scopeModel.Model?.ResourcePath != want ) scopeModel.Model = Model.Load( want );
				ShowEyeGlass( scopeModel, !through );
				// Looked through, the scope is drawn with the scene rather than over it, so the blur the game lays
				// over the view falls on it too, as in the game.
				// Lowered again, it goes back to the layer it was drawn on with the weapon.
				if ( through && _scopeLayer is null ) _scopeLayer = (scopeModel, scopeModel.RenderOptions.Game, scopeModel.RenderOptions.Overlay);
				if ( through )
				{
					scopeModel.RenderOptions.Game = true;
					scopeModel.RenderOptions.Overlay = false;
				}
				else RestoreScopeLayer();
			}
		}
		_scopeAtEye = through && scopePart is not null && sight is { Near: > 0f } ? scopePart : null;
		_nearView = sight?.Near ?? 0f;
		_scopeOffset = sight?.Offset;
		BlurWhileZoomed( sight?.Mask, sight?.Blur ?? 0f );

		if ( !through ) { _scopeReach = null; return; }

		// The movie's stage is 1024 by 768; on a wider screen more of it is shown to either side. The game
		// moves the picture to the middle of the screen in its own code; here that is done by where the
		// picture's ink turned out to lie the first time it was painted.
		float scale = Screen.Height / 768f;
		float wide = Screen.Width / scale;
		if ( screen.Opening is { } round && !_scopeMiddle.ContainsKey( file ) )
		{
			// The round of the scope belongs in the middle of the screen; the picture is painted again from there.
			_scopeMiddle[file] = new Vector2( ( round.x - Screen.Width * 0.5f ) / scale, ( round.y - Screen.Height * 0.5f ) / scale );
			screen.Touch();
		}
		_scopeMiddle.TryGetValue( file, out var shift );

		var hud = Scene.Camera.Hud;
		var all = new Rect( 0f, 0f, Screen.Width, Screen.Height );
		screen.Draw( hud, new Rect( 512f - wide * 0.5f + shift.x, shift.y, wide, 768f ), all );

		// How far out the scope's picture reaches from the middle of the screen, up and down (its crosshair's posts
		// end on the round of the glass): the scope's glass is made to reach as far. A picture of a few marks only
		// near the middle says nothing of the glass.
		_scopeReach = screen.Ink is { } ink && ink.Height > Screen.Height * 0.5f && ink.Height < Screen.Height * 0.95f
			? MathF.Max( Screen.Height * 0.5f - ink.Top, ink.Bottom - Screen.Height * 0.5f ) / Screen.Height
			: null;

	}

	/// <summary>
	/// The mouse wheel steps a sight with more than one zoom stage in and out while it is looked through, as in the
	/// game; the scope's movie shows the stage as its own zoom numbers do. Back at the first stage once lowered.
	/// </summary>
	void StepZoom( bool through, float[] stages, Hud.MovieScreen screen )
	{
		if ( !through || stages is not { Length: > 1 } )
		{
			if ( _aim < 0.5f ) _stage = 0;
		}
		else if ( !Input.MouseWheel.IsNearZeroLength )
		{
			int next = Math.Clamp( _stage + ( Input.MouseWheel.y > 0f ? 1 : -1 ), 0, stages.Length - 1 );
			// The wheel is the sight's while looking through, not the inventory's.
			Input.MouseWheel = default;
			Input.ReleaseAction( "SlotNext" );
			Input.ReleaseAction( "SlotPrev" );
			_stage = next;
		}

		_stageShown = _stage < _stageShown ? MathF.Max( _stage, _stageShown - Time.Delta * 4f ) : MathF.Min( _stage, _stageShown + Time.Delta * 4f );

		if ( screen is null ) return;
		// The movie's zoom numbers: its first frame shows the first stage, the frame its "zoom1_2" run stops at the second.
		foreach ( var item in screen.Root.FindAll( "ZoomLevel" ) )
		{
			if ( item.Clip is not { } level ) continue;
			int frame = _stage == 0 ? 0 : level.Definition.Stops.Where( x => x > 0 ).DefaultIfEmpty( 0 ).Min();
			if ( level.Frame != frame ) { level.Hold( frame ); screen.Touch(); }
		}
	}

	Weapons.ScopeBlur _blur;

	/// <summary>How far the scope's own picture reaches from the middle, as a share of the screen's height; null without one.</summary>
	float? _scopeReach;
	(ModelRenderer Renderer, bool Game, bool Overlay)? _scopeLayer;

	void RestoreScopeLayer()
	{
		if ( _scopeLayer is { } was && was.Renderer.IsValid() )
		{
			was.Renderer.RenderOptions.Game = was.Game;
			was.Renderer.RenderOptions.Overlay = was.Overlay;
		}
		_scopeLayer = null;
	}
	GameObject _ownEye;

	/// <summary>The model the game shows at the eye for a weapon's own scope, shown only while looked through.</summary>
	GameObject OwnEye( string model, bool through )
	{
		if ( !ViewModel.IsValid() ) return null;
		if ( !_ownEye.IsValid() )
		{
			_ownEye = new GameObject( ViewModel, false, "Scope at the eye" );
			_ownEye.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			var shown = _ownEye.AddComponent<ModelRenderer>();
			var like = ViewModel.Components.Get<ModelRenderer>( FindMode.EverythingInSelfAndDescendants );
			if ( like is not null ) shown.RenderOptions.Overlay = like.RenderOptions.Overlay;
			shown.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		var renderer = _ownEye.Components.Get<ModelRenderer>( FindMode.EverythingInSelf );
		if ( renderer.Model?.ResourcePath != model ) renderer.Model = Model.Load( model );
		// The game's model for the eye is made in its own frame, the game's: ahead along its second axis, up its third.
		_ownEye.LocalPosition = Vector3.Zero;
		_ownEye.LocalRotation = Rotation.FromYaw( -90f );
		_ownEye.Enabled = through;
		return _ownEye;
	}

	/// <summary>The game blurs the view as its zoom mode says while the weapon is raised to the eye.</summary>
	void BlurWhileZoomed( string mask, float amount )
	{
		bool wanted = !IsProxy && _aim > 0.01f && amount > 0f && !string.IsNullOrEmpty( mask ) && Scene.Camera.IsValid();
		if ( !wanted )
		{
			if ( _blur.IsValid() ) _blur.Enabled = false;
			return;
		}

		if ( !_blur.IsValid() || _blur.GameObject != Scene.Camera.GameObject )
		{
			_blur = Scene.Camera.GameObject.Components.Get<Weapons.ScopeBlur>( FindMode.EverythingInSelf )
				?? Scene.Camera.GameObject.Components.Create<Weapons.ScopeBlur>();
			_blur.Flags |= ComponentFlags.NotSaved | ComponentFlags.NotNetworked;
		}
		if ( _blur.MaskFile != mask )
		{
			_blur.MaskFile = mask;
			_blur.Mask = GameMount.Current?.LoadTexture( mask, false );
		}
		_blur.Amount = amount;
		_blur.Fade = Math.Clamp( _aim, 0f, 1f );
		_blur.Round = _scopeAtEye.IsValid();
		_blur.Enabled = _blur.Mask is not null;
	}

	/// <summary>The scope drawn at the eye while looked through, and the narrow view angle the game draws it with.</summary>
	GameObject _scopeAtEye;
	float _nearView;
	Vector3? _scopeOffset;

	/// <summary>
	/// The game draws a scope that is looked through with a view angle of its own, far narrower than the scene's,
	/// so its eyepiece rings the view. The same picture comes of keeping its depth and spreading it across the view
	/// by how much wider the scene's angle is.
	/// </summary>
	void DrawScopeAtEye( CameraComponent camera, in CameraView view )
	{
		var scope = _scopeAtEye;
		if ( !scope.IsValid() )
		{
			if ( _spread.IsValid() ) { _spread.WorldScale = Vector3.One; _spread = null; }
			return;
		}
		_spread = scope;
		if ( scope.Components.Get<BoneRider>() is { Enabled: true } rider ) rider.Enabled = false;

		// The game's view angles are measured top to bottom.
		float aspect = Screen.Width / MathF.Max( 1f, Screen.Height );
		// The scope is drawn as at the sight's first zoom stage whatever stage it is at: the game draws it with its
		// own fixed view angle, and the layer it is drawn on here does not narrow with the further stages.
		float first = Sight is { Stages.Length: > 0 } st ? Math.Max( 1f, st.Stages[0] ) : SightZoom;
		float fov = view.FieldOfView * ( 1f + ( SightZoom - 1f ) * _aim ) / ( 1f + ( first - 1f ) * _aim );
		float half = fov.DegreeToRadian() * 0.5f;
		float sceneHalf = camera.FovAxis == CameraComponent.Axis.Vertical ? half : MathF.Atan( MathF.Tan( half ) / aspect );
		float nearHalf = ( _nearView * 0.5f ).DegreeToRadian();
		float spread = MathF.Tan( sceneHalf ) / MathF.Max( MathF.Tan( nearHalf ), 0.0001f );
		spread = 1f + ( spread - 1f ) * Math.Clamp( ( _aim - 0.85f ) / 0.15f, 0f, 1f );

		// Across the view is every way but the one along it: the part's own axis nearest the view's is kept.
		var forward = view.Rotation.Forward;
		var rotation = scope.WorldRotation;
		float fx = MathF.Abs( Vector3.Dot( rotation.Forward, forward ) ), fy = MathF.Abs( Vector3.Dot( rotation.Left, forward ) ), fz = MathF.Abs( Vector3.Dot( rotation.Up, forward ) );
		scope.WorldScale = fx >= fy && fx >= fz ? new Vector3( 1f, spread, spread ) : fy >= fz ? new Vector3( spread, 1f, spread ) : new Vector3( spread, spread, 1f );

		// The game sets the scope before the eye by its own offset (across, ahead, up, in metres), its tube on the
		// line of sight.
		if ( _scopeOffset is { } offset && scope.Components.Get<ModelRenderer>()?.Model is { } model )
		{
			var middle = model.Bounds.Center;
			// The tube runs along the model's own axis nearest the line of sight.
			int along = fx >= fy && fx >= fz ? 0 : fy >= fz ? 1 : 2;
			// The tube's line is through the middle of its glass, where the game's file has a glass for it.
			if ( GameMount.Current?.SubsetMiddle( model.ResourcePath, "refraction" ) is { } glass ) middle = glass;
			middle[along] = 0f;
			// How far ahead is the game's; across, the tube is set on the line of sight, as the game's own
			// sideways offset is measured from the model's origin rather than from its tube.
			var want = view.Position + view.Rotation.Forward * offset.y * GameMount.Scale;
			scope.WorldPosition = want - rotation * ( middle * scope.WorldScale );

			// Where the game blurs around the scope, its tube is made as wide on the screen as the blur's sharp
			// round: the scope's rim rings the clear view and the blur starts at its edge.
			if ( _blur.IsValid() && _blur.Enabled && _blur.Round )
			{
				var glassMiddle = GameMount.Current?.SubsetMiddle( model.ResourcePath, "refraction" ) ?? model.Bounds.Center;
				// How wide the scope's glass looks from the eye: the farthest of its points from the line of sight,
				// each over its depth. The glass is made to fill the blur's sharp round, so all that is sharp is
				// the view through it, and the scope's body round it lies under the blur, as in the game.
				var eyeAt = view.Position;
				float rim = 0f, eye = 1f;
				if ( GameMount.Current?.SubsetPoints( model.ResourcePath, "refraction" ) is { Length: > 2 } glassPoints )
				{
					foreach ( var point in glassPoints )
					{
						float depth = Vector3.Dot( rotation * ( point * scope.WorldScale ) + scope.WorldPosition - eyeAt, forward );
						if ( depth <= 0.01f ) continue;
						var d = point - glassMiddle; d[along] = 0f;
						rim = MathF.Max( rim, d.Length / depth );
					}
				}
				float viewHalf = view.FieldOfView.DegreeToRadian() * 0.5f;
				float tanHalf = camera.FovAxis == CameraComponent.Axis.Vertical ? MathF.Tan( viewHalf ) : MathF.Tan( viewHalf ) / aspect;
				if ( rim > 0.01f && eye > 0.01f )
				{
					float across = ( _scopeReach ?? _blur.Clear ) * 2f * tanHalf / rim;
					float raised = Math.Clamp( ( _aim - 0.85f ) / 0.15f, 0f, 1f );
					across = 1f + ( across - 1f ) * raised;
					scope.WorldScale = along == 0 ? new Vector3( 1f, across, across ) : along == 1 ? new Vector3( across, 1f, across ) : new Vector3( across, across, 1f );
					scope.WorldPosition = want - rotation * ( middle * scope.WorldScale );
				}
			}

			// The game draws its weapons with a nearer near plane than the camera here has. A model for the eye that
			// starts closer than that is made larger about the eye by as much as it is moved off: it looks the same.
			float nearest = float.MaxValue;
			foreach ( var x in new[] { model.Bounds.Mins.x, model.Bounds.Maxs.x } )
				foreach ( var y in new[] { model.Bounds.Mins.y, model.Bounds.Maxs.y } )
					foreach ( var z in new[] { model.Bounds.Mins.z, model.Bounds.Maxs.z } )
						nearest = MathF.Min( nearest, Vector3.Dot( scope.WorldTransform.PointToWorld( new Vector3( x, y, z ) ) - view.Position, forward ) );
			float clear = camera.ZNear * 1.25f;
			if ( nearest < clear )
			{
				float grow = Math.Min( clear / MathF.Max( nearest, 0.01f ), 8f );
				scope.WorldScale *= grow;
				scope.WorldPosition = view.Position + ( scope.WorldPosition - view.Position ) * grow;
			}
			return;
		}

		var local = view.Rotation.Inverse * ( scope.WorldPosition - view.Position );
		scope.WorldPosition = view.Position + view.Rotation * new Vector3( local.x, local.y * spread, local.z * spread );
	}

	GameObject _spread;

	static Material _unseen;

	/// <summary>
	/// A scope's outer eyepiece glass (its "google" material) closes the tube while the scope is only carried; the
	/// game leaves it out while the scope is looked through, so the scope's own crosshair and inner glass show.
	/// </summary>
	static void ShowEyeGlass( ModelRenderer scope, bool shown )
	{
		if ( scope.Model is not { } model ) return;
		var materials = model.Materials.ToList();
		for ( int i = 0; i < materials.Count; i++ )
		{
			if ( materials[i].Shader?.ResourcePath?.Contains( "lens" ) == true ) continue;
			if ( !string.Equals( GameMount.Current?.SubMaterialOf( materials[i] ), "google", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( shown ) { scope.Materials.SetOverride( i, null ); continue; }
			_unseen ??= MakeUnseen();
			scope.Materials.SetOverride( i, _unseen );
		}
	}

	static Material MakeUnseen()
	{
		var material = Material.Create( "crytek_unseen", "shaders/crytek/cloak.shader" );
		material.Set( "Unseen", 1f );
		return material;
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
				_sinceShown = 0;
				shown = new GameObject( true, "Fitted " + name );
				shown.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
				shown.Tags.Add( "viewmodel" );
				var model = shown.AddComponent<ModelRenderer>();
				model.Model = Model.Load( ModelOf( entry ) );
				model.RenderOptions.Game = false;
				model.RenderOptions.Overlay = true;
				_shown[name] = shown;
			}

			if ( renderer.TryGetBoneTransform( JointOf( entry ), out var bone ) )
			{
				// The part rides on the weapon's model: the view is moved after this each frame, and a part left
				// standing in the world would trail a frame behind every turn of the head. Bone and model are read
				// at the same moment, so where the bone is against the model holds whatever the model does next.
				if ( shown.Parent != renderer.GameObject ) shown.SetParent( renderer.GameObject, false );
				if ( SeatOnBone )
				{
					var against = renderer.WorldTransform.ToLocal( bone );
					shown.LocalPosition = against.Position;
					shown.LocalRotation = against.Rotation;

					// Set again just before it is drawn, from the bone as the animation holds it then against the
					// model: a weapon swung about (raised to have its parts changed, say) would otherwise leave
					// the part a frame behind.
					var rider = shown.Components.GetOrCreate<BoneRider>();
					rider.Renderer = renderer;
					rider.Bone = JointOf( entry );
					rider.Offset = new global::Transform( Vector3.Zero, Rotation.Identity, 1f );
					rider.KeepScale = true;
					// A scope looked through is set at the eye instead (see DrawScopeAtEye).
					rider.Enabled = shown != _scopeAtEye;
					continue;
				}

				shown.WorldPosition = bone.Position;

				// A magazine is handled during a reload, so it turns with its own bone.
				var own = always ? renderer.Model.Bones.GetBone( JointOf( entry ) ) : null;
				// Measured on the rifle: a silencer or a scope set on its bone lies along the barrel to a tenth of a
				// degree, while one turned with the weapon's body alone lies a quarter turn across it.
				if ( SeatOnBone )
				{
					// The part was modelled about its own mounting point, so it simply sits on its bone and goes where that goes.
					shown.WorldRotation = bone.Rotation;
					continue;
				}

				if ( own is not null )
				{
					// How it sits on the weapon is learned while the weapon is simply held: there it faces the way
					// the weapon's body does. From then on it keeps that seat on its own bone, wherever the hand takes it.
					if ( !_seats.ContainsKey( name ) && Animator.IsValid() && Animator.Resting && !IsReloading && _sinceShown > 0.8f
						&& own.Parent is not null && renderer.TryGetBoneTransform( own.Parent.Name, out var held ) )
						_seats[name] = bone.Rotation.Inverse * ( held.Rotation * BindRotation( own.Parent ).Inverse );

					if ( _seats.TryGetValue( name, out var seat ) )
					{
						shown.WorldRotation = bone.Rotation * seat;
						continue;
					}
				}

				// The mounting bone says where; which way the part faces follows the body of the weapon it sits on,
				// since both were modelled facing the same way.
				var body = renderer.Model.Bones.GetBone( JointOf( entry ) )?.Parent;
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
	/// <summary>Whether a built in part takes its facing straight from its bone. Off falls back to the facing learned at rest.</summary>
	public static bool SeatOnBone { get; set; } = true;

	static Rotation BindRotation( BoneCollection.Bone bone )
	{
		var rotation = bone.LocalTransform.Rotation;
		for ( var parent = bone.Parent; parent is not null; parent = parent.Parent )
			rotation = parent.LocalTransform.Rotation * rotation;
		return rotation;
	}

	/// <summary>
	/// Which frame of the game's crosshair movie goes with each of this mount's kinds of crosshair. The game
	/// picks its crosshair in its own code, not in a file, so which goes with what is this mount's choice.
	/// </summary>
	public static Dictionary<string, int> GameCrosshairFrames { get; } = new()
	{
		["cross"] = 0, ["dot"] = 5, ["ring"] = 1, ["wide"] = 6, ["fine"] = 3, ["box"] = 2,
	};

	/// <summary>For trying the frames out: shows this frame of the game's crosshair movie whatever the weapon. Below zero is off.</summary>
	public static int ForceGameCrosshair { get; set; } = -1;

	static Hud.MovieScreen _crossScreen;
	static RealTimeSince _crossTried = 100f;
	static int _crossShows = -1;

	/// <summary>What the crosshair drawing last did, for finding out why one doesn't show.</summary>
	public static string CrosshairTrace { get; private set; } = "never asked";

	/// <summary>
	/// The wearer was hit from one side, 1 to 4 (front, right, back, left): the game's crosshair plays the mark on that
	/// side, as its own setDamageDirection does.
	/// </summary>
	public static void ShowHitSide( int side )
	{
		if ( _crossScreen is null || side < 1 || side > 4 ) return;
		var mark = _crossScreen.Root.Find( $"DamageDirection/Damage{side}" );
		if ( mark?.Clip is null ) return;
		mark.Clip.GotoLabel( "play", true );
		_crossScreen.Touch();
	}

	bool DrawGameCrosshair( Vector2 center, float fade )
	{
		CrosshairTrace = $"asked: use {Suit.ExoSuit.UseGameScreen} owner {Owner.IsValid()} movie {_crossScreen is not null} centre {center} fade {fade}";
		if ( !Suit.ExoSuit.UseGameScreen || !Owner.IsValid() || !Suit.ExoSuit.Of( Owner.GameObject ).IsValid() ) return false;

		int frame = ForceGameCrosshair >= 0 ? ForceGameCrosshair : GameCrosshairFrames.GetValueOrDefault( CrosshairStyle, 0 );
		return DrawGameCrosshairAt( Scene.Camera, center, frame, fade );
	}

	/// <summary>
	/// The game's crosshair movie (libs/ui/hud_crosshair.gfx) at this frame, centred on a point of the screen; for a hand
	/// weapon and for a gun on a vehicle alike. False where the movie can't be had.
	/// </summary>
	public static bool DrawGameCrosshairAt( CameraComponent camera, Vector2 center, int frame, float fade )
	{
		// Asked for again now and then while there is none: one that was open can be lost when the code is reloaded.
		if ( _crossScreen is null && _crossTried > 5f )
		{
			_crossTried = 0f;
			_crossScreen = Hud.MovieScreen.Open( "libs/ui/hud_crosshair.gfx" );
			if ( _crossScreen is not null )
			{
				// The crosshair and its marks for where a hit came from are wanted out of this movie; its other parts
				// answer to things the game does.
				foreach ( var name in new[] { "Line", "RootFriendlyCross", "RootInteractiveIcons" } )
					foreach ( var part in _crossScreen.Root.Items.Values )
						if ( string.Equals( part.Name, name, StringComparison.OrdinalIgnoreCase ) ) part.Hidden = true;
			}
		}

		var screen = _crossScreen;
		if ( screen is null || !camera.IsValid() ) return false;

		if ( frame != _crossShows )
		{
			_crossShows = frame;
			screen.Root.Find( "Root" )?.Clip?.Hold( frame );
			screen.Touch();
		}

		// The movie's stage is 1024 by 768 with the crosshair at its middle.
		float scale = Screen.Height / 768f;
		const float Half = 64f;
		var stage = new Rect( 512f - Half, 384f - Half, Half * 2f, Half * 2f );
		float size = MathF.Round( Half * 2f * scale );
		screen.Draw( camera.Hud, stage, new Rect( MathF.Round( center.x - size * 0.5f ), MathF.Round( center.y - size * 0.5f ), size, size ), Math.Clamp( fade, 0f, 1f ) );
		return true;
	}

	/// <summary>Which of this mount's crosshairs the weapon shows: dot, cross, wide, fine, ring or box.</summary>
	[Property] public string CrosshairStyle { get; set; } = "cross";

	/// <summary>How far apart the crosshair stands when the weapon is at rest, in pixels at 1080 lines.</summary>
	[Property] public float CrosshairGap { get; set; } = 7f;

	/// <summary>
	/// Each kind of weapon has a crosshair of its own, all drawn by this mount from plain strokes: a dot for
	/// pistols, a cross for rifles, a wider one for machine guns, a fine long one for marksman rifles, a ring of
	/// ticks for shotguns and corner brackets for launchers. It opens up with each shot and is put away while
	/// the weapon is raised to the eye or held up for fitting.
	/// </summary>
	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		if ( _fitting || _aim > 0.5f ) return;

		// With the suit on, the crosshair is the one the installed game keeps in its own files for this kind of weapon.
		if ( DrawGameCrosshair( center, 1f - _aim * 2f ) ) return;

		float scale = Screen.Height / 1080f;
		float fade = 1f - _aim * 2f;
		float gap = ( CrosshairGap + _kick * 12f ) * scale;
		float thin = MathF.Max( 1f, 2f * scale );
		// The strokes are gathered first and drawn at the end.
		var strokes = new List<Rect>();
		void Stroke( float x, float y, float width, float height ) =>
			strokes.Add( new Rect( center.x + x - width * 0.5f, center.y + y - height * 0.5f, width, height ) );

		void Cross( float length, bool top )
		{
			Stroke( -gap - length * 0.5f, 0f, length, thin );
			Stroke( gap + length * 0.5f, 0f, length, thin );
			Stroke( 0f, gap + length * 0.5f, thin, length );
			if ( top ) Stroke( 0f, -gap - length * 0.5f, thin, length );
		}

		switch ( CrosshairStyle )
		{
			case "dot":
				Stroke( 0f, 0f, thin * 1.5f, thin * 1.5f );
				Cross( 4f * scale, false );
				break;

			case "wide":
				Cross( 12f * scale, true );
				Stroke( 0f, 0f, thin, thin );
				break;

			case "fine":
				// Long hairlines that stop short of the middle, with nothing at the point of aim.
				thin = MathF.Max( 1f, scale );
				Cross( 22f * scale, true );
				break;

			case "ring":
				// Ticks standing round the spread of the shot.
				for ( int i = 0; i < 8; i++ )
				{
					float angle = i * MathF.PI / 4f;
					float radius = gap + 8f * scale;
					Stroke( MathF.Cos( angle ) * radius, MathF.Sin( angle ) * radius, thin * 1.5f, thin * 1.5f );
				}
				Stroke( 0f, 0f, thin, thin );
				break;

			case "box":
			{
				// Four corners of a frame.
				float half = gap + 10f * scale, arm = 9f * scale;
				for ( int sx = -1; sx <= 1; sx += 2 )
				for ( int sy = -1; sy <= 1; sy += 2 )
				{
					Stroke( sx * ( half - arm * 0.5f ), sy * half, arm, thin );
					Stroke( sx * half, sy * ( half - arm * 0.5f ), thin, arm );
				}
				Stroke( 0f, 0f, thin, thin );
				break;
			}

			default:
				Cross( 8f * scale, true );
				Stroke( 0f, 0f, thin, thin );
				break;
		}

		painter.Fill = Color.White.WithAlpha( 0.85f * fade );
		foreach ( var stroke in strokes ) painter.Rect( stroke, 0f );
	}
	void ClearFitted()
	{
		_seats.Clear();
		foreach ( var shown in _shown.Values )
			if ( shown.IsValid() ) shown.Destroy();
		_shown.Clear();

		if ( _lamp.IsValid() ) _lamp.GameObject.Destroy();
		_lamp = null;
		_fitting = false;

		// A weapon put away while its list is open gives the pointer back.
		if ( _pointerShown )
		{
			_pointerShown = false;
			Mouse.Visibility = MouseVisibility.Auto;
		}
		CloseFittingScreen();
	}

	bool _pointerShown;

	/// <summary>
	/// The game's own accessory screen, read out of its files and played as it is: each attachment point gets a
	/// copy of the movie's slot template at the place the game's layout file names, and each accessory that fits
	/// there a copy of the movie's item template. Nothing of the screen is drawn here; the movie draws itself.
	/// </summary>
	new sealed class Slot
	{
		public string Bone, Joint;
		public List<int> Indices;
		public MovieScreen Screen;
		public GfxFile.Affine Place;
		public MovieClip.Item Item;
		public readonly List<MovieClip.Item> Options = new();
		public Vector2 Offset;
		public Vector2 At = new( float.NaN, float.NaN );

		/// <summary>The left movie's own number, for a slot whose movie keeps none (the right-hand one), and where it stands in its template.</summary>
		public MovieClip.Item Number;
		public GfxFile.Affine NumberPlace, NumberMatrix;
	}

	List<Slot> _slots;
	MovieScreen _leftScreen, _rightScreen;
	int _hoveredSlot = -1, _hoveredOption = -1;

	const string LeftMovie = "libs/ui/hud_weaponaccessories.gfx";
	const string RightMovie = "libs/ui/hud_weaponaccessoriesright.gfx";

	/// <summary>The bar of the item template, in its own twips (the movie's shape 2).</summary>
	static readonly Rect ItemBar = new( 100f, 0f, 4480f, 442f );

	/// <summary>Where the game puts each attachment point's slot against the point itself, per weapon, from libs/ui/weaponaccessories.xml.</summary>
	static Dictionary<string, Dictionary<string, Vector2>> _layout;

	static Dictionary<string, Vector2> LayoutFor( string weapon )
	{
		if ( _layout is null )
		{
			_layout = new( StringComparer.OrdinalIgnoreCase );
			var data = GameMount.Current?.ReadFile( "libs/ui/weaponaccessories.xml" );
			if ( data is not null )
			{
				Dictionary<string, Vector2> current = null;
				var text = System.Text.Encoding.UTF8.GetString( data );
				foreach ( System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches( text,
					@"<(\w+)\s+X=""(-?[\d.]+)""\s+Y=""(-?[\d.]+)""\s*/>|<(\w+)>" ) )
				{
					if ( m.Groups[4].Success )
					{
						current = new Dictionary<string, Vector2>( StringComparer.OrdinalIgnoreCase );
						_layout[m.Groups[4].Value] = current;
					}
					else if ( current is not null )
					{
						current[m.Groups[1].Value] = new Vector2(
							float.Parse( m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture ),
							float.Parse( m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture ) );
					}
				}
			}
		}

		var key = ( weapon ?? "" ).Replace( " ", "" );
		return _layout.TryGetValue( key, out var found ) ? found : null;
	}

	/// <summary>The clip the movie keeps its slot template in, the template, and where that clip stands on the stage.</summary>
	static (MovieClip Parent, MovieClip.Item Template, GfxFile.Affine Place) FindTemplate( MovieClip clip, GfxFile.Affine place )
	{
		foreach ( var item in clip.Items.Values )
		{
			if ( string.Equals( item.Name, "SlotTemplate", StringComparison.OrdinalIgnoreCase ) ) return (clip, item, place);
			if ( item.Clip is null ) continue;
			var deeper = FindTemplate( item.Clip, item.Matrix.Then( place ) );
			if ( deeper.Parent is not null ) return deeper;
		}
		return default;
	}

	static MovieClip.Item Copy( GfxFile movie, MovieClip.Item template, int depth, GfxFile.Affine matrix ) => new()
	{
		Depth = depth,
		Character = template.Character,
		Clip = template.Clip is null ? null : new MovieClip( movie, template.Clip.Definition ),
		Matrix = matrix,
		Multiply = template.Multiply,
		Name = template.Name,
	};

	void BuildSlots()
	{
		_slots = new List<Slot>();
		_leftScreen = MovieScreen.Open( LeftMovie );
		_rightScreen = MovieScreen.Open( RightMovie ) ?? _leftScreen;
		if ( _leftScreen is null ) return;

		var layout = LayoutFor( DisplayName );
		var byBone = new Dictionary<string, Slot>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < Accessories.Count; i++ )
		{
			string bone = Bone( Accessories[i] );
			if ( !byBone.TryGetValue( bone, out var slot ) )
			{
				slot = new Slot { Bone = bone, Joint = JointOf( Accessories[i] ), Indices = new List<int>() };
				if ( layout is not null && layout.TryGetValue( bone, out var offset ) ) slot.Offset = offset;
				byBone[bone] = slot;
				_slots.Add( slot );
			}
			slot.Indices.Add( i );
		}

		foreach ( var screen in new[] { _leftScreen, _rightScreen }.Distinct() )
		{
			screen.Detail = 0.6f;
			var (_, template, _) = FindTemplate( screen.Root, GfxFile.Affine.Identity );
			if ( template is not null ) template.Hidden = true;
		}
	}

	/// <summary>Put each slot's copy of the template where its attachment point is on the screen, on the side it opens to.</summary>
	void PlaceSlots( float scale, Rect stage )
	{
		var camera = Scene.Camera;
		var renderer = ViewModel.IsValid() ? ViewModel.Components.Get<SkinnedModelRenderer>( FindMode.EverythingInSelfAndDescendants ) : null;
		if ( !camera.IsValid() || !renderer.IsValid() ) return;

		var points = new Vector2[_slots.Count];
		float middle = 0f;
		for ( int s = 0; s < _slots.Count; s++ )
		{
			points[s] = renderer.TryGetBoneTransform( _slots[s].Joint, out var bone )
				? camera.PointToScreenPixels( bone.Position )
				: new Vector2( Screen.Width * 0.5f, Screen.Height * 0.5f );
			middle += points[s].x / _slots.Count;
		}
		if ( _slots.Count < 2 ) middle = Screen.Width * 0.5f;

		for ( int s = 0; s < _slots.Count; s++ )
		{
			var slot = _slots[s];
			// The layout file measures in the movie's pixels.
			var at = points[s] / scale + slot.Offset;

			// A list opens away from the weapon, unless it would run off that edge of the screen.
			const float ListWidth = 330f;
			bool right = points[s].x >= middle;
			if ( right && at.x + ListWidth > stage.Width ) right = false;
			else if ( !right && at.x - ListWidth < 0f ) right = true;

			var screen = right ? _rightScreen : _leftScreen;
			if ( slot.Item is not null && slot.Screen != screen ) Unplace( slot );
			var twips = new Vector2( ( at.x + stage.Left ) * 20f, at.y * 20f );

			if ( slot.Item is null )
			{
				var (parent, template, place) = FindTemplate( screen.Root, GfxFile.Affine.Identity );
				if ( template is null ) continue;

				slot.Screen = screen;
				slot.Place = place;
				slot.Item = Copy( screen.Movie, template, 1000 + s, template.Matrix );
				parent.Items[slot.Item.Depth] = slot.Item;

				var option = slot.Item.Clip?.Find( "ItemTemplate" );
				if ( option is not null )
				{
					option.Hidden = true;
					for ( int k = 0; k < slot.Indices.Count; k++ )
					{
						var matrix = option.Matrix;
						matrix.Ty += k * ( ItemBar.Height + 40f ) * option.Matrix.D;
						var copy = Copy( screen.Movie, option, 100 + k, matrix );
						slot.Item.Clip.Items[copy.Depth] = copy;
						slot.Options.Add( copy );
					}
				}

				var controller = slot.Item.Clip?.Find( "Controller_Button" );
				if ( controller is not null ) controller.Hidden = true;
				foreach ( var number in slot.Item.Clip?.FindAll( "numberName" ) ?? Enumerable.Empty<MovieClip.Item>() )
					if ( number.Clip is null ) number.Text = $"{s + 1}";

				// The right-hand movie keeps no number on its slot; the left one's stands in, where it would stand on a left slot.
				if ( slot.Item.Clip?.Find( "numberName" ) is null && screen != _leftScreen )
				{
					var (leftParent, leftTemplate, leftPlace) = FindTemplate( _leftScreen.Root, GfxFile.Affine.Identity );
					var own = leftTemplate?.Clip?.Items.Values.FirstOrDefault( x => string.Equals( x.Name, "numberName", StringComparison.OrdinalIgnoreCase ) );
					if ( own is not null )
					{
						slot.Number = Copy( _leftScreen.Movie, own, 2000 + s, own.Matrix );
						slot.NumberMatrix = own.Matrix;
						slot.NumberPlace = leftPlace;
						leftParent.Items[slot.Number.Depth] = slot.Number;
						foreach ( var number in slot.Number.Clip?.FindAll( "numberName" ) ?? Enumerable.Empty<MovieClip.Item>() )
							if ( number.Clip is null ) number.Text = $"{s + 1}";
						_leftScreen.Touch();
					}
				}

				screen.Touch();
			}

			if ( ( slot.At - twips ).Length < 10f ) continue;
			slot.At = twips;

			// From the stage back into the clip the template stands in.
			if ( !slot.Place.Invert( out var back ) ) continue;
			var m = slot.Item.Matrix;
			m.Tx = back.A * twips.x + back.C * twips.y + back.Tx;
			m.Ty = back.B * twips.x + back.D * twips.y + back.Ty;
			slot.Item.Matrix = m;
			screen.Touch();

			if ( slot.Number is not null && slot.NumberPlace.Invert( out var numberBack ) )
			{
				var n = slot.NumberMatrix;
				n.Tx += numberBack.A * twips.x + numberBack.C * twips.y + numberBack.Tx;
				n.Ty += numberBack.B * twips.x + numberBack.D * twips.y + numberBack.Ty;
				slot.Number.Matrix = n;
				_leftScreen.Touch();
			}
		}
	}

	void Unplace( Slot slot )
	{
		if ( slot.Item is null ) return;
		var (parent, _, _) = FindTemplate( slot.Screen.Root, GfxFile.Affine.Identity );
		parent?.Items.Remove( slot.Item.Depth );
		slot.Item = null;

		if ( slot.Number is not null )
		{
			var (leftParent, _, _) = FindTemplate( _leftScreen.Root, GfxFile.Affine.Identity );
			leftParent?.Items.Remove( slot.Number.Depth );
			slot.Number = null;
			_leftScreen.Touch();
		}
		slot.Options.Clear();
		slot.At = new Vector2( float.NaN, float.NaN );
		slot.Screen.Touch();
	}

	/// <summary>Show on each item what it is and whether it is fitted, with the movie's own states for it.</summary>
	void MarkSlots()
	{
		for ( int s = 0; s < _slots.Count; s++ )
		{
			var slot = _slots[s];
			if ( slot.Item is null ) continue;
			bool changed = false;

			var circle = slot.Item.Clip?.Find( "Circle" )?.Clip;
			if ( circle is not null )
			{
				circle.Playing = false;
				int want = s == _hoveredSlot ? 1 : 0;
				if ( circle.Frame != want ) { circle.GotoLabel( want == 1 ? "Over" : "Off", false ); changed = true; }
			}

			for ( int k = 0; k < slot.Options.Count; k++ )
			{
				var under = slot.Options[k].Clip?.Find( "Button_under" );
				if ( under?.Clip is null ) continue;
				under.Clip.Playing = false;

				string name = NameOf( Accessories[slot.Indices[k]] );
				bool lit = IsFitted( name ) || ( s == _hoveredSlot && k == _hoveredOption );
				int want = lit ? 1 : 0;
				if ( under.Clip.Frame != want ) { under.Clip.Hold( want ); changed = true; }

				// The lit state swaps the label for one of its own without a name, so the words go on whatever text stands there.
				string words = GameText( name ) ?? name.ToUpperInvariant();
				foreach ( var item in under.Clip.Items.Values )
				{
					if ( item.Clip is not null || item.Text == words ) continue;
					if ( item.Character != 0 && slot.Screen.Movie.Texts.ContainsKey( item.Character ) ) { item.Text = words; changed = true; }
				}
			}

			if ( changed ) slot.Screen.Touch();
		}
	}

	/// <summary>Which item of which slot lies under a point of the screen.</summary>
	(int Slot, int Option) OptionUnder( Vector2 point, float scale, Rect stage )
	{
		if ( _slots is null ) return (-1, -1);

		for ( int s = 0; s < _slots.Count; s++ )
		{
			var slot = _slots[s];
			if ( slot.Item is null ) continue;

			for ( int k = 0; k < slot.Options.Count; k++ )
			{
				var toStage = slot.Options[k].Matrix.Then( slot.Item.Matrix ).Then( slot.Place );
				Vector2 Corner( float x, float y )
				{
					float tx = toStage.A * x + toStage.C * y + toStage.Tx, ty = toStage.B * x + toStage.D * y + toStage.Ty;
					return new Vector2( ( tx / 20f - stage.Left ) * scale, ty / 20f * scale );
				}

				var a = Corner( ItemBar.Left, ItemBar.Top );
				var b = Corner( ItemBar.Right, ItemBar.Bottom );
				var rect = new Rect( MathF.Min( a.x, b.x ), MathF.Min( a.y, b.y ), MathF.Abs( b.x - a.x ), MathF.Abs( b.y - a.y ) );
				if ( rect.IsInside( point ) ) return (s, k);
			}
		}

		return (-1, -1);
	}

	/// <summary>Fit the clicked accessory in place of whatever else sits on that point, or take it off when it is already on.</summary>
	void Choose( int slotIndex, int option )
	{
		if ( _slots is null || slotIndex < 0 || slotIndex >= _slots.Count ) return;
		var slot = _slots[slotIndex];
		if ( option < 0 || option >= slot.Indices.Count ) return;

		string name = NameOf( Accessories[slot.Indices[option]] );
		bool on = IsFitted( name );

		var fitted = Fitted.Split( ',', StringSplitOptions.RemoveEmptyEntries ).ToList();
		foreach ( int idx in slot.Indices ) fitted.Remove( NameOf( Accessories[idx] ) );
		if ( !on ) fitted.Add( name );

		Fitted = string.Join( ",", fitted );
		Play( $"mount://{GameMount.MountIdent}/sounds/weapons/weapons_accessories/change_firemode_01.vsnd", 0.8f, 1f );
	}

	/// <summary>The movie's stage as it stands on this screen: its height fills the screen, its middle in the middle.</summary>
	static (float Scale, Rect Stage) StageOnScreen()
	{
		float scale = Screen.Height / 768f;
		float wide = Screen.Width / scale;
		return (scale, new Rect( 683f - wide * 0.5f, 0f, wide, 768f ));
	}

	void UpdateFittingScreen()
	{
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		if ( !ViewModel.IsValid() ) return;
		if ( _slots is null ) BuildSlots();
		if ( _leftScreen is null )
		{
			_slots = null;
			return;
		}

		var (scale, stage) = StageOnScreen();
		PlaceSlots( scale, stage );

		(_hoveredSlot, _hoveredOption) = OptionUnder( Mouse.Position, scale, stage );
		if ( _hoveredSlot >= 0 && Input.Pressed( "attack1" ) ) Choose( _hoveredSlot, _hoveredOption );

		MarkSlots();

		float fade = Math.Min( 1f, _sinceFitting * 5f );
		var dest = new Rect( 0f, 0f, Screen.Width, Screen.Height );
		// The left movie goes on top: it carries the numbers of the right-hand slots too.
		if ( _rightScreen != _leftScreen ) _rightScreen.Draw( camera.Hud, stage, dest, fade );
		_leftScreen.Draw( camera.Hud, stage, dest, fade );

		BlurBehind( camera, fade );
	}

	DepthOfField _blurBehind;

	/// <summary>
	/// While the weapon is held up to be fitted the world behind it goes out of focus, as in the game, and the
	/// weapon stays sharp. The game does this in its engine code rather than in any file, so it is the engine's
	/// own depth of field here.
	/// </summary>
	void BlurBehind( CameraComponent camera, float amount )
	{
		if ( !_blurBehind.IsValid() )
		{
			_blurBehind = camera.GameObject.Components.Create<DepthOfField>();
			_blurBehind.Flags |= ComponentFlags.NotSaved | ComponentFlags.Hidden;
			_blurBehind.FrontBlur = false;
			_blurBehind.BackBlur = true;
			_blurBehind.FocalDistance = 30f;
			_blurBehind.FocusRange = 70f;
		}

		// Sharp out past the far end of the weapon and all fitted to it, barrel and silencer included.
		float reach = 60f;
		if ( ViewModel.IsValid() )
		{
			var eye = camera.WorldPosition;
			var ahead = camera.WorldRotation.Forward;
			foreach ( var part in ViewModel.Components.GetAll<ModelRenderer>( FindMode.EnabledInSelfAndDescendants ) )
			{
				var box = part.Bounds;
				foreach ( var corner in box.Corners ) reach = MathF.Max( reach, Vector3.Dot( corner - eye, ahead ) );
			}
			foreach ( var shown in _shown.Values )
				if ( shown.IsValid() && shown.Components.Get<ModelRenderer>() is { } fitted )
					foreach ( var corner in fitted.Bounds.Corners ) reach = MathF.Max( reach, Vector3.Dot( corner - eye, ahead ) );
		}
		reach = MathF.Min( reach + 15f, 250f );
		_blurBehind.FocalDistance = reach * 0.5f;
		_blurBehind.FocusRange = reach;
		_blurBehind.BlurSize = 30f * amount;
	}

	void CloseFittingScreen()
	{
		if ( _blurBehind.IsValid() ) _blurBehind.Destroy();
		_blurBehind = null;
		_slots = null;
		_leftScreen = _rightScreen = null;
		_hoveredSlot = _hoveredOption = -1;
	}

	/// <summary>What the game shows on screen for one of its names, from its English text tables; null when it has none.</summary>
	static string GameText( string key ) => CrysisMount.Hud.GameTexts.Find( key );
}
