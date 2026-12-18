using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Suit;

/// <summary>
/// The wearer's body while the suit is on: the game's own nanosuit (objects/characters/human/us/nanosuit/nanosuit_us.cdf,
/// the whole suit as the game's other suited men wear it; the player's own fp3p one is split for the first person view
/// and lacks its upper half outside it), in place of the sandbox's figure and its clothes.
/// Seen from outside it is drawn whole. From the eye it is drawn as the game draws the player's (player.lua,
/// UpdateDraw): of the player's first person body (nanosuit_us_fp3p.cdf) only the lower body, the legs seen looking
/// down, while the whole suit still casts its shadow; the arms are the held weapon's own.
/// Its materials follow the suit's mode as the game's do (nanosuit_us_strength.mtl and the like beside its own).
/// Taking the suit off brings the sandbox's figure back as it was.
/// </summary>
public sealed partial class ExoSuit
{
	const string SuitBodyFile = "objects/characters/human/us/nanosuit/nanosuit_us.cdf";
	const string FirstPersonBodyFile = "objects/characters/human/us/nanosuit/nanosuit_us_fp3p.cdf";

	/// <summary>Wear the game's suit as the body. Off, the sandbox's own figure stays.</summary>
	[ConVar( "crysis_suit_body", Help = "Show the Crysis nanosuit as your body while wearing the suit." )]
	public static bool SuitBody { get; set; } = true;

	/// <summary>How a sandbox figure's part was drawn before it was put out of sight.</summary>
	readonly record struct KeptLook( bool Game, bool Overlay, ModelRenderer.ShadowRenderType Shadows );

	readonly Dictionary<ModelRenderer, KeptLook> _hiddenFigure = new();
	GameObject _suitBody;
	SkinnedModelRenderer _suitBodyRenderer;
	SkinnedModelRenderer _suitLegsRenderer;
	Characters.CharacterAnimator _suitAnimator;
	RealTimeSince _sinceFigureLook = 10f;
	int _bodyMode = -1;

	void UpdateBody()
	{
		var figure = _player.IsValid() ? _player.Renderer : null;
		if ( !SuitBody || IsProxy || !figure.IsValid() )
		{
			RestoreBody();
			return;
		}

		if ( !_suitBody.IsValid() && !WearSuitBody( figure ) ) return;

		// The sandbox dresses its figure afresh now and then (clothes put on after loading, a change of outfit):
		// whatever new it has is put out of sight as well.
		if ( _sinceFigureLook > 0.5f )
		{
			_sinceFigureLook = 0f;
			HideFigure( figure.GameObject );
		}

		KeepFigureHidden();

		// From outside the whole suit is seen; from the eye its shadow, and the legs.
		bool outside = _player.ThirdPerson;
		var shadows = outside ? ModelRenderer.ShadowRenderType.On : ModelRenderer.ShadowRenderType.ShadowsOnly;
		if ( _suitBodyRenderer.RenderType != shadows && !CloakLook.IsCloaked( _suitBodyRenderer ) ) _suitBodyRenderer.RenderType = shadows;
		if ( _suitLegsRenderer.IsValid() && _suitLegsRenderer.Enabled == outside ) _suitLegsRenderer.Enabled = !outside;
		FollowWithLegs();

		if ( _suitAnimator.IsValid() ) _suitAnimator.Crouched = _player.IsDucking;

		DressForMode();
	}

	bool WearSuitBody( SkinnedModelRenderer figure )
	{
		var mount = GameMount.Current;
		if ( mount is null || !mount.FileExists( SuitBodyFile ) ) return false;
		var model = Model.Load( mount.AssetPath( Characters.CharacterLoader.ModelPath( SuitBodyFile ) ) );
		if ( model is null || model.IsError ) return false;

		// It goes with the figure it stands in for: where it stands, and the way it turns.
		_suitBody = new GameObject( figure.GameObject, true, "Suit body" );
		_suitBody.Flags |= GameObjectFlags.NotNetworked;
		_suitBody.LocalTransform = global::Transform.Zero;
		_suitBodyRenderer = _suitBody.AddComponent<SkinnedModelRenderer>();
		_suitBodyRenderer.Model = model;
		_suitBodyRenderer.UseAnimGraph = false;
		_suitAnimator = _suitBody.AddComponent<Characters.CharacterAnimator>();
		_suitAnimator.Renderer = _suitBodyRenderer;
		_suitAnimator.Alert = true;
		_bodyMode = -1;
		MakeAimHelpers();

		// The legs seen from the eye: posed as the whole suit is, drawn without a shadow of their own. They stand apart
		// from the player's objects, which the sandbox tags as the viewer's and leaves out of its own first person view.
		var legs = Model.Load( mount.AssetPath( Characters.CharacterLoader.ModelPath( FirstPersonBodyFile, Characters.CharacterLoader.FirstPersonPart ) ) );
		if ( legs is not null && !legs.IsError )
		{
			var legsObject = new GameObject( true, "Suit legs" );
			legsObject.Flags |= GameObjectFlags.NotNetworked;
			_suitLegsRenderer = legsObject.AddComponent<SkinnedModelRenderer>();
			_suitLegsRenderer.Model = legs;
			_suitLegsRenderer.UseAnimGraph = false;
			_suitLegsRenderer.BoneMergeTarget = _suitBodyRenderer;
			_suitLegsRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}

		HideFigure( figure.GameObject );
		return true;
	}

	/// <summary>
	/// Put the sandbox's figure and its clothes out of sight. They are not switched off: a figure switched off is not
	/// moved either, and the sandbox's own weapons are held in its hands. They are drawn in no layer instead, with no
	/// shadow; the cloak leaves them be.
	/// </summary>
	void HideFigure( GameObject figure )
	{
		foreach ( var part in figure.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) )
		{
			if ( _hiddenFigure.ContainsKey( part ) ) continue;
			if ( Under( part.GameObject, _suitBody ) ) continue;
			// What the figure holds (a sandbox weapon's model in its hand) is still shown.
			if ( part.GameObject != figure && !part.GameObject.Tags.Has( "clothing" ) && !IsClothing( part.GameObject, figure ) ) continue;

			CloakLook.Leave( part );
			_hiddenFigure[part] = new KeptLook( part.RenderOptions.Game, part.RenderOptions.Overlay, part.RenderType );
			part.RenderOptions.Game = false;
			part.RenderOptions.Overlay = false;
			part.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
	}

	/// <summary>
	/// The sandbox's controller sets how its figure is drawn again each frame (first or third person): it is put back
	/// out of sight after that, and once more just before the frame is drawn.
	/// </summary>
	void KeepFigureHidden()
	{
		foreach ( var part in _hiddenFigure.Keys )
		{
			if ( !part.IsValid() ) continue;
			if ( part.RenderOptions.Game ) part.RenderOptions.Game = false;
			if ( part.RenderOptions.Overlay ) part.RenderOptions.Overlay = false;
			if ( part.RenderType != ModelRenderer.ShadowRenderType.Off ) part.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
	}

	/// <summary>
	/// The legs take the whole suit's pose bone for bone, against their own place: they are kept where the suit stands.
	/// </summary>
	void FollowWithLegs()
	{
		if ( _suitLegsRenderer.IsValid() && _suitBodyRenderer.IsValid() ) _suitLegsRenderer.WorldTransform = _suitBodyRenderer.WorldTransform;
	}

	/// <summary>The legs stand apart from the wearer: the cloak is put on them with the rest.</summary>
	void VeilLegs( bool veiled )
	{
		if ( _suitLegsRenderer.IsValid() ) CloakLook.Set( _suitLegsRenderer.GameObject, veiled );
	}

	static bool Under( GameObject part, GameObject root )
	{
		if ( !root.IsValid() ) return false;
		for ( var at = part; at is not null; at = at.Parent )
			if ( at == root ) return true;
		return false;
	}

	static bool IsClothing( GameObject part, GameObject figure )
	{
		for ( var at = part; at is not null && at != figure; at = at.Parent )
			if ( at.Tags.Has( "clothing" ) ) return true;
		return false;
	}

	/// <summary>Take the game's suit off the body: the sandbox's figure is drawn again as it was.</summary>
	void RestoreBody()
	{
		if ( _suitLegsRenderer.IsValid() ) _suitLegsRenderer.GameObject.Destroy();
		if ( _suitBody.IsValid() ) _suitBody.Destroy();
		_suitBody = null;
		_suitBodyRenderer = null;
		_suitLegsRenderer = null;
		_suitAnimator = null;

		foreach ( var (part, kept) in _hiddenFigure )
		{
			if ( !part.IsValid() ) continue;
			CloakLook.Heed( part );
			part.RenderOptions.Game = kept.Game;
			part.RenderOptions.Overlay = kept.Overlay;
			part.RenderType = kept.Shadows;
		}
		_hiddenFigure.Clear();
	}

	/// <summary>The suit's colours for its mode, from the game's files beside its own: strength, speed, cloak.</summary>
	void DressForMode()
	{
		int wanted = (int)Mode;
		if ( wanted == _bodyMode || !_suitBodyRenderer.IsValid() ) return;
		_bodyMode = wanted;

		var mount = GameMount.Current;
		if ( mount is null ) return;
		string ending = Mode switch { SuitMode.Dash => "_speed", SuitMode.Force => "_strength", SuitMode.Veil => "_cloak", _ => "" };

		Dress( _suitBodyRenderer, SuitBodyFile, ending, mount );
		if ( _suitLegsRenderer.IsValid() ) Dress( _suitLegsRenderer, FirstPersonBodyFile, ending, mount );
	}

	static void Dress( SkinnedModelRenderer renderer, string file, string ending, GameMount mount )
	{
		var materials = renderer.Model.Materials.ToList();
		for ( int i = 0; i < materials.Count; i++ )
		{
			// Each of the model's materials is named for the file it came from and its place in it: file.mtl#part.
			string name = materials[i]?.Name ?? "";
			int mark = name.LastIndexOf( '#' );
			int from = name.IndexOf( "objects/", StringComparison.OrdinalIgnoreCase );
			if ( ending.Length == 0 || mark < 0 || from < 0 || !name[..mark].EndsWith( ".mtl", StringComparison.OrdinalIgnoreCase ) )
			{
				renderer.Materials.SetOverride( i, null );
				continue;
			}

			string dress = name[from..( mark - 4 )] + ending;
			if ( !mount.FileExists( dress + ".mtl" ) || !int.TryParse( name[( mark + 1 )..].Split( '.' )[0], out int part ) )
			{
				renderer.Materials.SetOverride( i, null );
				continue;
			}
			renderer.Materials.SetOverride( i, mount.LoadMaterial( file, dress, part ) );
		}
	}
}
