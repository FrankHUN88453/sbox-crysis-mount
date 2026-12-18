using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Suit;

/// <summary>
/// Puts the cloak on whatever a cloaked suit wears and holds: every model under a root is drawn with the mount's cloak
/// material (the game's weave, noise and spark colours read from its files), casts no shadow, and gets back what it
/// had when the cloak goes down.
/// </summary>
public static class CloakLook
{
	readonly record struct Kept( Material Override, ModelRenderer.ShadowRenderType Shadows, bool Copy );

	static readonly Dictionary<ModelRenderer, Kept> _kept = new();
	static readonly HashSet<ModelRenderer> _left = new();

	/// <summary>Leave a model as it is when the cloak goes on: one that is out of sight already.</summary>
	public static void Leave( ModelRenderer renderer )
	{
		if ( _kept.Remove( renderer, out var kept ) )
		{
			renderer.MaterialOverride = kept.Override;
			renderer.RenderType = kept.Shadows;
		}
		_left.Add( renderer );
	}

	/// <summary>Cloak a model left alone by <see cref="Leave"/> again, as any other.</summary>
	public static void Heed( ModelRenderer renderer ) => _left.Remove( renderer );

	/// <summary>Whether the cloak is on a model now.</summary>
	public static bool IsCloaked( ModelRenderer renderer ) => _kept.ContainsKey( renderer );

	/// <summary>Cloak or uncloak every model under <paramref name="root"/>. Cheap to call again with the same answer.</summary>
	public static void Set( GameObject root, bool cloaked )
	{
		if ( !root.IsValid() ) return;
		var cloak = cloaked ? GameMount.Current?.CloakMaterial : null;
		if ( cloaked && cloak is null ) return;

		foreach ( var renderer in root.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) )
		{
			if ( _left.Contains( renderer ) ) continue;
			if ( cloaked )
			{
				// The cloak draws what lies behind: the scene has to keep a copy of the frame for it. The scene
				// object can be made afresh, so this is asked again each time.
				var drawn = renderer.SceneObject;
				if ( _kept.ContainsKey( renderer ) )
				{
					if ( drawn.IsValid() ) drawn.Flags.WantsFrameBufferCopy = true;
					continue;
				}
				_kept[renderer] = new Kept( renderer.MaterialOverride, renderer.RenderType, drawn.IsValid() && drawn.Flags.WantsFrameBufferCopy );
				renderer.MaterialOverride = cloak;
				renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
				if ( drawn.IsValid() ) drawn.Flags.WantsFrameBufferCopy = true;
			}
			else if ( _kept.Remove( renderer, out var kept ) )
			{
				renderer.MaterialOverride = kept.Override;
				renderer.RenderType = kept.Shadows;
				if ( renderer.SceneObject.IsValid() ) renderer.SceneObject.Flags.WantsFrameBufferCopy = kept.Copy;
			}
		}

		// Forget models that were destroyed while cloaked.
		if ( _kept.Count > 64 || !cloaked )
		{
			var gone = new List<ModelRenderer>();
			foreach ( var pair in _kept ) if ( !pair.Key.IsValid() ) gone.Add( pair.Key );
			foreach ( var renderer in gone ) _kept.Remove( renderer );
		}

		if ( _kept.Count == 0 ) DropScreen();
	}

	static GameObject _screen;

	/// <summary>
	/// The game's cloak reads what lies behind from a copy of the whole frame. This engine copies only the part of the
	/// screen its readers cover, so while anything is cloaked an unseen sheet of the cloak's shader stands across the
	/// whole view in front of the camera, and the copy holds all of the frame, as the game's does.
	/// </summary>
	static void HoldScreen()
	{
		var scene = Game.ActiveScene;
		var camera = scene?.Camera;
		var material = GameMount.Current?.CloakScreenMaterial;
		if ( !camera.IsValid() || material is null ) return;

		if ( !_screen.IsValid() || _screen.Scene != scene )
		{
			_screen = new GameObject( true, "Cloak screen copy" ) { Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden };
			var sheet = _screen.Components.Create<ModelRenderer>();
			sheet.Model = Model.Load( "models/dev/plane.vmdl" );
			sheet.MaterialOverride = material;
			sheet.RenderType = ModelRenderer.ShadowRenderType.Off;
		}

		// Just past the near plane, facing the camera, and far wider than the view: the plane model is 100 units across.
		float away = MathF.Max( camera.ZNear * 2f, 4f );
		var view = camera.WorldRotation;
		_screen.WorldPosition = camera.WorldPosition + view.Forward * away;
		_screen.WorldRotation = Rotation.LookAt( view.Up, -view.Forward );
		_screen.WorldScale = away * 0.5f;

		var drawn = _screen.Components.Get<ModelRenderer>()?.SceneObject;
		if ( drawn.IsValid() ) drawn.Flags.WantsFrameBufferCopy = true;
	}

	static void DropScreen()
	{
		if ( _screen.IsValid() ) _screen.Destroy();
		_screen = null;
	}

	/// <summary>
	/// How far into its change the cloak is, in seconds since it came up. The view bends in and the weave fills over a
	/// little more than half a second, its colours parting for a moment when it is full, while sparks run over the model.
	/// </summary>
	public static void Feed( float sinceUp )
	{
		var cloak = GameMount.Current?.CloakMaterial;
		if ( cloak is null ) return;
		HoldScreen();

		float rise = Math.Clamp( sinceUp / 0.6f, 0f, 1f );
		float settle = Math.Clamp( ( sinceUp - 0.6f ) / 0.6f, 0f, 1f );
		cloak.Set( "Bend", rise );
		cloak.Set( "Weaving", sinceUp < 0.6f ? rise : 1f - 0.15f * settle );
		cloak.Set( "Sparks", Math.Max( 0f, 1f - sinceUp / 1.2f ) );
	}
}
