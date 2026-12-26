#if TOOLS
using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Editor.Assets;
using OpenCommonwealth.Services;
using Radicle.Interop;
using FormKey = Radicle.Interop.FormKey;
using Tree = Godot.Tree;
using Vector2 = Godot.Vector2;
using Vector3 = Godot.Vector3;

namespace OpenCommonwealth.Studio.Assets;

/// <summary>
/// Tabbed inspection and editing studio for NIF meshes &amp; BGSM/BGEM materials,
/// HKX animation timelines/events, and SWF/AS3 interface movies.
/// </summary>
[Tool]
public partial class NifHkxSwfStudioDock : VBoxContainer
{
    public const string PanelId = "garden_studio.media_studio";

    private readonly NifMaterialStudioModel _nifModel = new();
    private readonly MediaPipelineModel _mediaModel = new();

    // NIF tab controls
    private readonly SubViewportContainer _previewContainer;
    private readonly SubViewport _previewViewport;
    private readonly Node3D _previewPivot;
    private readonly Camera3D _previewCamera;
    private readonly Label _previewCaption;
    private readonly Tree _nifNodeTree;
    private bool _draggingPreview;
    private Vector2 _lastDragPos;
    private float _orbitYaw = 0.65f;
    private float _orbitPitch = -0.25f;
    private float _orbitDistance = 2.0f;
    private Vector3 _orbitTarget = Vector3.Zero;
    private readonly Tree _collisionTree;
    private readonly Tree _auditTree;
    private readonly LineEdit _diffuseEdit;
    private readonly LineEdit _normalEdit;
    private readonly LineEdit _specularEdit;
    private readonly SpinBox _alphaSpin;
    private readonly SpinBox _roughnessSpin;
    private readonly CheckBox _emissiveCheck;
    private readonly Label _nifStatusPill;

    // HKX tab controls
    private readonly Tree _hkxBoneTree;
    private readonly Tree _hkxEventTree;
    private readonly HSlider _timelineSlider;
    private readonly Label _timelineLabel;
    private HkxClipSummary? _activeClip;

    // SWF tab controls
    private readonly Tree _swfSymbolTree;
    private readonly Tree _swfClassTree;
    private readonly Label _swfInfoLabel;

    public NifMaterialStudioModel NifModel => _nifModel;
    public MediaPipelineModel MediaModel => _mediaModel;

    public event Action<MaterialParameterSet>? MaterialApplied;
    public event Action<int>? AuditAutoFixed;
    public event Action<float>? TimelineScrubbed;

    public static StudioPanelDescriptor CreateDescriptor() => new()
    {
        Id = PanelId,
        Title = "NIF / HKX / SWF Studio",
        IconName = "assets",
        FallbackEditorIcon = "MeshInstance3D",
        Category = StudioCategory.AssetsAudio,
        DefaultSlot = EditorDock.DockSlot.LeftUl,
        Workspaces = [StudioWorkspaceId.AssetsAndPackaging],
        Order = 20,
        Factory = () => new NifHkxSwfStudioDock(),
    };

    public NifHkxSwfStudioDock()
    {
        Name = "NifHkxSwfStudioDock";
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var tabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        AddChild(tabs);

        // --- Tab 1: NIF & Materials ---
        var nifTab = new VBoxContainer { Name = "NIF & Materials" };
        nifTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var nifBar = new HBoxContainer();
        nifBar.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var auditBtn = StudioTheme.SecondaryButton("Run Audit");
        auditBtn.Pressed += () =>
        {
            _nifModel.RunAudit();
            RefreshNifView();
        };
        nifBar.AddChild(auditBtn);

        var fixBtn = StudioTheme.PrimaryButton("Auto-Fix Issues", StudioTheme.CategoryAccent(StudioCategory.AssetsAudio), 120);
        fixBtn.Pressed += () =>
        {
            int count = _nifModel.AutoFixAll();
            RefreshNifView();
            AuditAutoFixed?.Invoke(count);
        };
        nifBar.AddChild(fixBtn);

        _nifStatusPill = StudioTheme.StatusPill("No mesh loaded", StudioTheme.TextMeta);
        nifBar.AddChild(_nifStatusPill);
        nifTab.AddChild(nifBar);

        // Zero-squish horizontal split: BIG full-height 3D Model Viewport on the left,
        // clean tabbed inspector (Mesh Hierarchy | BGSM Materials | Audit & Collision) on the right.
        var nifSplit = new HSplitContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        nifSplit.AddThemeConstantOverride("separation", StudioTheme.Px(10));

        var previewCard = StudioTheme.CardPanel(6);
        previewCard.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        previewCard.SizeFlagsVertical = SizeFlags.ExpandFill;
        previewCard.SizeFlagsStretchRatio = 1.25f;
        var previewWrap = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        previewWrap.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var previewFrame = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(StudioTheme.Px(320), StudioTheme.Px(360)),
        };
        previewFrame.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.075f, 0.095f, 0.130f, 1.0f),
            CornerRadiusTopLeft = 6,
            CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6,
            CornerRadiusBottomRight = 6,
        });

        _previewContainer = new SubViewportContainer
        {
            Stretch = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Stop,
        };
        _previewContainer.GuiInput += OnPreviewGuiInput;

        _previewViewport = new SubViewport
        {
            OwnWorld3D = true,
            TransparentBg = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            Msaa3D = Viewport.Msaa.Msaa4X,
            Size = new Vector2I(640, 480),
        };
        var env = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.55f, 0.62f, 0.72f, 1.0f),
            AmbientLightEnergy = 0.22f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
        };
        _previewViewport.AddChild(new WorldEnvironment { Environment = env });

        var keyLight = new DirectionalLight3D
        {
            LightEnergy = 0.95f,
            LightColor = new Color(1.0f, 0.96f, 0.90f),
            RotationDegrees = new Vector3(-35, 42, 0),
        };
        _previewViewport.AddChild(keyLight);

        var fillLight = new DirectionalLight3D
        {
            LightEnergy = 0.35f,
            LightColor = new Color(0.65f, 0.82f, 1.0f),
            RotationDegrees = new Vector3(18, -140, 0),
        };
        _previewViewport.AddChild(fillLight);

        _previewPivot = new Node3D { Name = "PreviewModelRoot" };
        _previewViewport.AddChild(_previewPivot);

        _previewCamera = new Camera3D
        {
            Fov = 36.0f,
            Near = 0.005f,
            Far = 500.0f,
            Current = true,
            Environment = env,
        };
        _previewViewport.AddChild(_previewCamera);
        UpdatePreviewCamera();

        _previewContainer.AddChild(_previewViewport);
        previewFrame.AddChild(_previewContainer);
        previewWrap.AddChild(previewFrame);

        _previewCaption = StudioTheme.FieldLabel("Click any .nif in the Asset Browser to preview in 3D (drag to orbit, scroll to zoom).", 0);
        previewWrap.AddChild(_previewCaption);
        previewCard.AddChild(previewWrap);
        nifSplit.AddChild(previewCard);

        // Clean right-side tabbed inspector (zero vertical stacking!)
        var inspectorTabs = new TabContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.0f,
        };

        var hierarchyTab = new VBoxContainer { Name = "Mesh Hierarchy" };
        hierarchyTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        _nifNodeTree = CreateGrid("Node", "Type", "Verts / Tris", "Material");
        _nifNodeTree.SizeFlagsVertical = SizeFlags.ExpandFill;
        hierarchyTab.AddChild(_nifNodeTree);
        inspectorTabs.AddChild(hierarchyTab);

        var matTab = new VBoxContainer { Name = "BGSM Materials" };
        matTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var matCard = StudioTheme.CardPanel(10);
        var matGrid = new GridContainer { Columns = 2 };
        matGrid.AddThemeConstantOverride("h_separation", StudioTheme.Px(10));
        matGrid.AddThemeConstantOverride("v_separation", StudioTheme.Px(6));

        matGrid.AddChild(StudioTheme.FieldLabel("Diffuse"));
        _diffuseEdit = StudioTheme.Field("textures/...");
        matGrid.AddChild(_diffuseEdit);

        matGrid.AddChild(StudioTheme.FieldLabel("Normal"));
        _normalEdit = StudioTheme.Field("textures/..._n.dds");
        matGrid.AddChild(_normalEdit);

        matGrid.AddChild(StudioTheme.FieldLabel("Specular"));
        _specularEdit = StudioTheme.Field("textures/..._s.dds");
        matGrid.AddChild(_specularEdit);

        matGrid.AddChild(StudioTheme.FieldLabel("Alpha"));
        _alphaSpin = new SpinBox { MinValue = 0, MaxValue = 1, Step = 0.01, Value = 1.0 };
        matGrid.AddChild(_alphaSpin);

        matGrid.AddChild(StudioTheme.FieldLabel("Roughness"));
        _roughnessSpin = new SpinBox { MinValue = 0, MaxValue = 1, Step = 0.01, Value = 0.5 };
        matGrid.AddChild(_roughnessSpin);

        matGrid.AddChild(StudioTheme.FieldLabel("Emissive"));
        _emissiveCheck = new CheckBox { Text = "Enabled" };
        matGrid.AddChild(_emissiveCheck);

        var matWrap = new VBoxContainer();
        matWrap.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        matWrap.AddChild(matGrid);
        var matActionRow = new HBoxContainer();
        matActionRow.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        var applyMatBtn = StudioTheme.SecondaryButton("Apply Material Edits");
        applyMatBtn.Pressed += OnApplyMaterialPressed;
        matActionRow.AddChild(applyMatBtn);

        var openPbrmBtn = StudioTheme.PrimaryButton("Open in PBRM Material Editor", StudioTheme.CategoryAccent(StudioCategory.AssetsAudio), 190);
        openPbrmBtn.TooltipText = "Launch Bungo's PBRM Material Editor on the current material.";
        openPbrmBtn.Pressed += OnOpenInPbrmEditorPressed;
        matActionRow.AddChild(openPbrmBtn);
        matWrap.AddChild(matActionRow);
        matCard.AddChild(matWrap);
        matTab.AddChild(matCard);
        inspectorTabs.AddChild(matTab);

        var auditTab = new VBoxContainer { Name = "Audit & Collision" };
        auditTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));
        auditTab.AddChild(StudioTheme.SectionTitle("Collision Summary", StudioCategory.AssetsAudio));
        _collisionTree = CreateGrid("Block", "Type", "Target", "Size");
        _collisionTree.SizeFlagsVertical = SizeFlags.ExpandFill;
        auditTab.AddChild(_collisionTree);
        auditTab.AddChild(StudioTheme.SectionTitle("NIF Audit Findings", StudioCategory.Diagnostics));
        _auditTree = CreateGrid("Severity", "Code", "Node", "Message");
        _auditTree.SizeFlagsVertical = SizeFlags.ExpandFill;
        auditTab.AddChild(_auditTree);
        inspectorTabs.AddChild(auditTab);

        nifSplit.AddChild(inspectorTabs);
        nifTab.AddChild(nifSplit);

        tabs.AddChild(nifTab);

        // --- Tab 2: HKX Animation ---
        var hkxTab = new VBoxContainer { Name = "HKX Animation" };
        hkxTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        var scrubRow = new HBoxContainer();
        scrubRow.AddThemeConstantOverride("separation", StudioTheme.Px(8));
        _timelineLabel = new Label { Text = "0.00s / 0.00s", CustomMinimumSize = new Vector2(StudioTheme.Px(96), 0) };
        _timelineLabel.AddThemeColorOverride("font_color", StudioTheme.TextBody);
        scrubRow.AddChild(_timelineLabel);

        _timelineSlider = new HSlider
        {
            MinValue = 0,
            MaxValue = 1,
            Step = 0.01,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        _timelineSlider.ValueChanged += OnTimelineChanged;
        scrubRow.AddChild(_timelineSlider);
        hkxTab.AddChild(scrubRow);

        hkxTab.AddChild(StudioTheme.SectionTitle("Skeleton Bones", StudioCategory.AssetsAudio));
        _hkxBoneTree = CreateGrid("Bone Index", "Bone Name");
        _hkxBoneTree.CustomMinimumSize = new Vector2(0, StudioTheme.Px(140));
        hkxTab.AddChild(_hkxBoneTree);

        hkxTab.AddChild(StudioTheme.SectionTitle("Event Markers", StudioCategory.AssetsAudio));
        _hkxEventTree = CreateGrid("Time", "Event", "Track");
        _hkxEventTree.CustomMinimumSize = new Vector2(0, StudioTheme.Px(120));
        hkxTab.AddChild(_hkxEventTree);

        tabs.AddChild(hkxTab);

        // --- Tab 3: SWF / AS3 UI ---
        var swfTab = new VBoxContainer { Name = "SWF / AS3 UI" };
        swfTab.AddThemeConstantOverride("separation", StudioTheme.Px(6));

        _swfInfoLabel = new Label { Text = "No SWF movie loaded." };
        _swfInfoLabel.AddThemeColorOverride("font_color", StudioTheme.TextMeta);
        swfTab.AddChild(_swfInfoLabel);

        swfTab.AddChild(StudioTheme.SectionTitle("Timeline Symbols & Labels", StudioCategory.ScriptsUi));
        _swfSymbolTree = CreateGrid("Kind", "Name");
        _swfSymbolTree.CustomMinimumSize = new Vector2(0, StudioTheme.Px(140));
        swfTab.AddChild(_swfSymbolTree);

        swfTab.AddChild(StudioTheme.SectionTitle("AS3 Script Classes", StudioCategory.ScriptsUi));
        _swfClassTree = CreateGrid("Class Name");
        _swfClassTree.CustomMinimumSize = new Vector2(0, StudioTheme.Px(140));
        swfTab.AddChild(_swfClassTree);

        tabs.AddChild(swfTab);
    }

    public bool LoadRealNifPreview(string virtualPath)
    {
        if (string.IsNullOrWhiteSpace(virtualPath))
            return false;

        try
        {
            string? resolvedPath = TextureService.ResolveNif(virtualPath);
            if (string.IsNullOrWhiteSpace(resolvedPath))
                return false;
            byte[]? bytes = OpenCommonwealth.Services.Hkx.LooseAssetBytes.ReadFile(resolvedPath);
            if (bytes is null || bytes.Length == 0)
                return false;

            var nifMesh = NifMesh.Read(bytes, unitsPerMetre: 0f, flipWinding: true, audit: false);
            if (nifMesh.Parts.Length == 0)
                return false;

            foreach (Node child in _previewPivot.GetChildren())
            {
                _previewPivot.RemoveChild(child);
                child.QueueFree();
            }

            var nodeSummaries = new List<NifNodeSummary>(nifMesh.Parts.Length);
            MaterialParameterSet? firstMaterial = null;
            bool hasBounds = false;
            Vector3 minBound = Vector3.Zero;
            Vector3 maxBound = Vector3.Zero;

            for (int p = 0; p < nifMesh.Parts.Length; p++)
            {
                var part = nifMesh.Parts[p];
                if (part.VertexCount <= 0 || part.Indices.Length < 3 || part.Positions.Length < part.VertexCount * 3)
                    continue;

                var verts = new Vector3[part.VertexCount];
                for (int v = 0; v < part.VertexCount; v++)
                {
                    var pos = new Vector3(
                        part.Positions[v * 3],
                        part.Positions[v * 3 + 1],
                        part.Positions[v * 3 + 2]);
                    verts[v] = pos;
                    if (!hasBounds)
                    {
                        minBound = pos;
                        maxBound = pos;
                        hasBounds = true;
                    }
                    else
                    {
                        minBound = new Vector3(
                            Math.Min(minBound.X, pos.X),
                            Math.Min(minBound.Y, pos.Y),
                            Math.Min(minBound.Z, pos.Z));
                        maxBound = new Vector3(
                            Math.Max(maxBound.X, pos.X),
                            Math.Max(maxBound.Y, pos.Y),
                            Math.Max(maxBound.Z, pos.Z));
                    }
                }

                var indices = new int[part.Indices.Length];
                for (int idx = 0; idx < part.Indices.Length; idx++)
                    indices[idx] = (int)part.Indices[idx];

                Vector3[] normals = MeshWinding.VertexNormals(verts, indices);
                if (part.Normals is not null && part.Normals.Length >= part.VertexCount * 3)
                {
                    for (int v = 0; v < part.VertexCount; v++)
                    {
                        var n = new Vector3(
                            part.Normals[v * 3],
                            part.Normals[v * 3 + 1],
                            part.Normals[v * 3 + 2]);
                        if (n.LengthSquared() > 0.001)
                            normals[v] = n.Normalized();
                    }
                }

                var arrays = new Godot.Collections.Array();
                arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = verts;
                arrays[(int)Mesh.ArrayType.Normal] = normals;
                arrays[(int)Mesh.ArrayType.Index] = indices;

                if (part.Uv0 is not null && part.Uv0.Length >= part.VertexCount * 2)
                {
                    var uvs = new Vector2[part.VertexCount];
                    for (int v = 0; v < part.VertexCount; v++)
                        uvs[v] = new Vector2(part.Uv0[v * 2], part.Uv0[v * 2 + 1]);
                    arrays[(int)Mesh.ArrayType.TexUV] = uvs;
                }

                var arrayMesh = new ArrayMesh();
                arrayMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);

                string matPath = string.Empty;
                var stdMat = new StandardMaterial3D
                {
                    AlbedoColor = new Color(0.42f, 0.45f, 0.50f),
                    Roughness = 0.68f,
                    Metallic = 0.0f,
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel,
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                };

                if (part.Material >= 0 && part.Material < nifMesh.Materials.Length)
                {
                    var mat = nifMesh.Materials[part.Material];
                    matPath = !string.IsNullOrWhiteSpace(mat.RootMaterial) ? mat.RootMaterial : mat.Diffuse;

                    if (!string.IsNullOrWhiteSpace(mat.Diffuse))
                    {
                        string? pngPath = TextureService.GetTexturePngPath(string.Empty, mat.Diffuse);
                        if (!string.IsNullOrWhiteSpace(pngPath) && System.IO.File.Exists(pngPath))
                        {
                            var img = Image.LoadFromFile(pngPath);
                            if (img is not null && !img.IsEmpty())
                            {
                                stdMat.AlbedoTexture = ImageTexture.CreateFromImage(img);
                                stdMat.AlbedoColor = Colors.White;
                            }
                        }
                    }

                    if (firstMaterial is null)
                    {
                        firstMaterial = new MaterialParameterSet
                        {
                            MaterialPath = matPath,
                            DiffusePath = mat.Diffuse,
                            NormalPath = mat.Normal,
                            SpecularPath = mat.SmoothSpec,
                            Alpha = 1.0f,
                            Roughness = 0.5f,
                            EmissiveEnabled = mat.EmissiveMultiple > 0.01f,
                            EmissiveMultiple = mat.EmissiveMultiple,
                        };
                    }
                }

                var meshNode = new MeshInstance3D
                {
                    Name = string.IsNullOrWhiteSpace(part.Name) ? $"Part_{p}" : part.Name,
                    Mesh = arrayMesh,
                    MaterialOverride = stdMat,
                };
                _previewPivot.AddChild(meshNode);

                nodeSummaries.Add(new NifNodeSummary(
                    BlockIndex: part.Block,
                    Name: string.IsNullOrWhiteSpace(part.Name) ? $"BSTriShape_{p}" : part.Name,
                    Type: part.Skin is not null ? "SkinnedMesh" : "BSTriShape",
                    ParentIndex: 0,
                    VertexCount: part.VertexCount,
                    TriangleCount: part.Indices.Length / 3,
                    IsSkinned: part.Skin is not null,
                    MaterialPath: matPath));
            }

            if (nodeSummaries.Count == 0)
                return false;

            if (hasBounds)
            {
                _orbitTarget = (minBound + maxBound) * 0.5;
                double radius = Math.Max(0.05, (maxBound - minBound).Length() * 0.5);
                _orbitDistance = (float)(radius * 1.75);
                _orbitYaw = 0.78f;
                _orbitPitch = -0.18f;
                UpdatePreviewCamera();
            }

            _nifModel.LoadMesh(virtualPath, nodeSummaries, material: firstMaterial);
            RefreshNifView();
            _previewCaption.Text = $"LIVE 3D: {System.IO.Path.GetFileName(virtualPath)} ({_nifModel.TotalVertices:N0} verts, {_nifModel.TotalTriangles:N0} tris) — drag to orbit";
            return true;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"Garden Studio NIF 3D preview failed for '{virtualPath}': {ex.Message}");
            return false;
        }
    }

    private void OnPreviewGuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb)
        {
            if (mb.ButtonIndex == MouseButton.Left)
            {
                _draggingPreview = mb.Pressed;
                _lastDragPos = mb.Position;
            }
            else if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed)
            {
                _orbitDistance = Math.Max(0.1f, _orbitDistance * 0.88f);
                UpdatePreviewCamera();
            }
            else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed)
            {
                _orbitDistance = Math.Min(100.0f, _orbitDistance * 1.14f);
                UpdatePreviewCamera();
            }
        }
        else if (@event is InputEventMouseMotion mm && _draggingPreview)
        {
            var delta = mm.Position - _lastDragPos;
            _lastDragPos = mm.Position;
            _orbitYaw -= (float)delta.X * 0.01f;
            _orbitPitch = Math.Clamp(_orbitPitch - (float)delta.Y * 0.01f, -1.35f, 1.35f);
            UpdatePreviewCamera();
        }
    }

    private void UpdatePreviewCamera()
    {
        double cosPitch = Math.Cos(_orbitPitch);
        var offset = new Vector3(
            Math.Sin(_orbitYaw) * cosPitch * _orbitDistance,
            -Math.Sin(_orbitPitch) * _orbitDistance,
            Math.Cos(_orbitYaw) * cosPitch * _orbitDistance);
        _previewCamera.LookAtFromPosition(_orbitTarget + offset, _orbitTarget, Vector3.Up);
    }

    public void RefreshNifView()
    {
        _nifNodeTree.Clear();
        var nodeRoot = _nifNodeTree.CreateItem();
        foreach (var node in _nifModel.Nodes)
        {
            var item = _nifNodeTree.CreateItem(nodeRoot);
            item.SetText(0, node.Name);
            item.SetText(1, node.Type);
            item.SetText(2, $"{node.VertexCount} / {node.TriangleCount}");
            item.SetText(3, node.MaterialPath);
        }

        _diffuseEdit.Text = _nifModel.Material.DiffusePath;
        _normalEdit.Text = _nifModel.Material.NormalPath;
        _specularEdit.Text = _nifModel.Material.SpecularPath;
        _alphaSpin.Value = _nifModel.Material.Alpha;
        _roughnessSpin.Value = _nifModel.Material.Roughness;
        _emissiveCheck.ButtonPressed = _nifModel.Material.EmissiveEnabled;

        _collisionTree.Clear();
        var colRoot = _collisionTree.CreateItem();
        foreach (var col in _nifModel.Collisions)
        {
            var item = _collisionTree.CreateItem(colRoot);
            item.SetText(0, col.BlockIndex.ToString());
            item.SetText(1, col.Type);
            item.SetText(2, col.TargetNodeName);
            item.SetText(3, $"{col.ByteSize} B");
        }

        _auditTree.Clear();
        var auditRoot = _auditTree.CreateItem();
        foreach (var issue in _nifModel.AuditIssues)
        {
            var item = _auditTree.CreateItem(auditRoot);
            item.SetText(0, issue.Severity.ToString());
            item.SetText(1, issue.Code);
            item.SetText(2, issue.NodeName);
            item.SetText(3, issue.Message);
        }

        _nifStatusPill.Text = $"{_nifModel.Nodes.Count} nodes | {_nifModel.AuditIssues.Count} findings";
    }

    public void LoadHkxClip(HkxClipSummary clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        _activeClip = clip;
        _timelineSlider.MaxValue = Math.Max(0.01, clip.DurationSec);
        _timelineSlider.Value = 0;
        _timelineLabel.Text = $"0.00s / {clip.DurationSec:0.00}s";

        _hkxBoneTree.Clear();
        var boneRoot = _hkxBoneTree.CreateItem();
        for (int i = 0; i < clip.BoneNames.Count; i++)
        {
            var item = _hkxBoneTree.CreateItem(boneRoot);
            item.SetText(0, i.ToString());
            item.SetText(1, clip.BoneNames[i]);
        }

        _hkxEventTree.Clear();
        var evRoot = _hkxEventTree.CreateItem();
        foreach (var ev in clip.Events)
        {
            var item = _hkxEventTree.CreateItem(evRoot);
            item.SetText(0, $"{ev.TimeSec:0.000}s");
            item.SetText(1, ev.Text);
            item.SetText(2, ev.TrackName);
        }
    }

    public void LoadSwfSummary(SwfInspectSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        _swfInfoLabel.Text = $"{summary.Path} — {summary.FrameCount} frames @ {summary.FrameRate:0.#} fps | {summary.TagCount} tags | AS3: {summary.ActionScript3}";

        _swfSymbolTree.Clear();
        var symRoot = _swfSymbolTree.CreateItem();
        foreach (var sym in summary.TimelineSymbols)
        {
            var item = _swfSymbolTree.CreateItem(symRoot);
            item.SetText(0, "Symbol");
            item.SetText(1, sym);
        }
        foreach (var label in summary.FrameLabels)
        {
            var item = _swfSymbolTree.CreateItem(symRoot);
            item.SetText(0, "Label");
            item.SetText(1, label);
        }

        _swfClassTree.Clear();
        var clsRoot = _swfClassTree.CreateItem();
        foreach (var cls in summary.ScriptClasses)
        {
            var item = _swfClassTree.CreateItem(clsRoot);
            item.SetText(0, cls);
        }
    }

    private void OnApplyMaterialPressed()
    {
        _nifModel.SetTexturePaths(_diffuseEdit.Text, _normalEdit.Text, _specularEdit.Text);
        _nifModel.SetAlpha((float)_alphaSpin.Value);
        _nifModel.SetRoughness((float)_roughnessSpin.Value);
        _nifModel.SetEmissive(_emissiveCheck.ButtonPressed, _nifModel.Material.EmissiveColor, _nifModel.Material.EmissiveMultiple);
        _nifModel.RunAudit();
        RefreshNifView();
        MaterialApplied?.Invoke(_nifModel.Material);
    }

    private void OnOpenInPbrmEditorPressed()
    {
        string projectRoot = ProjectSettings.GlobalizePath("res://");
        var plan = PbrmEditorBridgeModel.BuildGuiLaunchPlan(projectRoot, _nifModel.Material.MaterialPath);
        if (!plan.IsAvailable || string.IsNullOrWhiteSpace(plan.ExecutablePath))
        {
            _nifStatusPill.Text = "PBRM Editor not built yet (build pbrm_editor via CMake)";
            _nifStatusPill.AddThemeColorOverride("font_color", StudioTheme.StatusWarning);
            GD.PushWarning(plan.StatusMessage);
            return;
        }

        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = plan.ExecutablePath,
                UseShellExecute = false,
            };
            foreach (string arg in plan.Arguments)
                startInfo.ArgumentList.Add(arg);
            System.Diagnostics.Process.Start(startInfo);
            _nifStatusPill.Text = "Launched PBRM Material Editor";
            _nifStatusPill.AddThemeColorOverride("font_color", StudioTheme.StatusOk);
        }
        catch (Exception ex)
        {
            _nifStatusPill.Text = $"PBRM launch failed: {ex.Message}";
            _nifStatusPill.AddThemeColorOverride("font_color", StudioTheme.StatusError);
        }
    }

    private void OnTimelineChanged(double value)
    {
        float seconds = (float)value;
        _mediaModel.SetTimelineCursor(seconds, _activeClip);
        float duration = _activeClip?.DurationSec ?? 0f;
        _timelineLabel.Text = $"{seconds:0.00}s / {duration:0.00}s";
        TimelineScrubbed?.Invoke(seconds);
    }

    private static Tree CreateGrid(params string[] columns)
    {
        var tree = new Tree
        {
            Columns = columns.Length,
            ColumnTitlesVisible = true,
            HideRoot = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        for (int i = 0; i < columns.Length; i++)
            tree.SetColumnTitle(i, columns[i]);
        StudioTheme.StyleGrid(tree);
        return tree;
    }
}
#endif
