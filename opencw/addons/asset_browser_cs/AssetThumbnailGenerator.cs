#if TOOLS
using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.AssetLibrary;
using OpenCommonwealth.Editor;

namespace OpenCommonwealth.AssetBrowser;

[Tool]
public partial class AssetThumbnailGenerator : Node
{
	private SubViewport _viewport = null!;
	private Camera3D _camera = null!;
	private readonly ThumbnailQueue<Job> _queue = new();
	private bool _busy;

	private readonly struct Job
	{
		public readonly string Path;
		public readonly Action<string, Texture2D?> Callback;

		public Job(string path, Action<string, Texture2D?> callback)
		{
			Path = path;
			Callback = callback;
		}
	}

	public override void _Ready()
	{
		_viewport = new SubViewport
		{
			Size = new Vector2I(256, 256),
			RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
			OwnWorld3D = true,
		};
		AddChild(_viewport);

		EditorThumbnailEnvironment.Attach(_viewport);

		_camera = new Camera3D { Current = true };
		_viewport.AddChild(_camera);
	}

	public void GenerateForScene(string scenePath, Action<string, Texture2D?> callback, Func<bool> stale)
	{
		_queue.Enqueue(new Job(scenePath, callback), stale);
		if (!_busy)
		{
			_ = ProcessNext();
		}
	}

	private async System.Threading.Tasks.Task ProcessNext()
	{
		_busy = true;
		try
		{
			while (_queue.TryDequeue(out Job job))
			{
				await Render(job.Path, job.Callback);
			}
		}
		finally
		{
			_busy = false;
		}
	}

	private async System.Threading.Tasks.Task Render(string scenePath, Action<string, Texture2D?> callback)
	{
		Node? instance = null;
		Texture2D? result = null;
		try
		{
			result = await RenderScene(scenePath, node => instance = node);
		}
		catch (Exception error)
		{
			GD.PushWarning($"Thumbnail for {scenePath} failed: {error.Message}");
		}
		finally
		{
			if (instance != null && GodotObject.IsInstanceValid(instance)) instance.QueueFree();
			_viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
		}
		Finish(callback, scenePath, result);
	}

	private async System.Threading.Tasks.Task<Texture2D?> RenderScene(string scenePath, Action<Node> track)
	{
		if (!ResourceLoader.Exists(scenePath)) return null;

		Node? instance;
		using (var packed = ResourceLoader.Load<PackedScene>(scenePath))
			instance = packed?.Instantiate();
		if (instance == null) return null;
		track(instance);
		_viewport.AddChild(instance);

		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

		Aabb aabb = GetGlobalAabb(instance);
		if (aabb.Size == Vector3.Zero) return null;

		aabb = aabb.Abs();
		Vector3 center = aabb.Position + aabb.Size * 0.5f;
		float radius = (float)aabb.Size.Length() * 0.5f;

		Vector3 camDir = new Vector3(1.0f, 1.0f, 1.0f).Normalized();
		float camDist = radius * 2.5f;
		var xform = _camera.GlobalTransform;
		xform.Origin = center + camDir * camDist;
		_camera.GlobalTransform = xform;
		_camera.LookAt(center, Vector3.Up);

		float fovRad = 2.0f * Mathf.Atan(radius / camDist);
		_camera.Fov = Mathf.RadToDeg(fovRad) / 0.9f;

		_viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

		using Image? img = _viewport.GetTexture()?.GetImage();
		if (img == null) return null;
		img.Resize(256, 256);
		return ImageTexture.CreateFromImage(img);
	}

	private void Finish(Action<string, Texture2D?> callback, string scenePath, Texture2D? tex)
	{
		try { callback?.Invoke(scenePath, tex); }
		catch (Exception error) { GD.PushWarning($"Thumbnail callback for {scenePath} failed: {error.Message}"); }
	}

	private static Aabb GetGlobalAabb(Node node)
	{
		var aabb = new Aabb();
		bool first = true;

		if (node is MeshInstance3D meshNode && meshNode.Mesh != null)
		{
			Aabb local = meshNode.Mesh.GetAabb();
			Vector3[] corners =
			{
				local.Position,
				local.Position + new Vector3(local.Size.X, 0, 0),
				local.Position + new Vector3(0, local.Size.Y, 0),
				local.Position + new Vector3(0, 0, local.Size.Z),
				local.Position + new Vector3(local.Size.X, local.Size.Y, 0),
				local.Position + new Vector3(local.Size.X, 0, local.Size.Z),
				local.Position + new Vector3(0, local.Size.Y, local.Size.Z),
				local.Position + local.Size,
			};
			foreach (Vector3 c in corners)
			{
				Vector3 world = meshNode.GlobalTransform * c;
				if (first)
				{
					aabb.Position = world;
					aabb.Size = Vector3.Zero;
					first = false;
				}
				else
				{
					aabb = aabb.Expand(world);
				}
			}
		}

		foreach (Node child in node.GetChildren())
		{
			Aabb childAabb = GetGlobalAabb(child);
			if (childAabb.Size != Vector3.Zero)
			{
				aabb = first ? childAabb : aabb.Merge(childAabb);
				first = false;
			}
		}

		return aabb;
	}
}
#endif
