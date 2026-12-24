using System.Collections.Generic;
using System.Globalization;
using EFT.UI.WeaponModding;
using UnityEngine;
using WTT_CAG.Client.Config;
using WTT_CAG.Client.Core;
using WTT_CAG.Client.Core.HelmetAccessories;
using UInput = UnityEngine.Input;

namespace WTT_CAG.Client.Content.HelmetAccessories;

// Move/rotate gizmo for fitting helmet accessories in an inspect window. Edit key starts and stops, R switches
// move and rotate, T goes to the next accessory, right-drag turns the helmet, scroll zooms. Edits are a draft until Save. Disabled except while editing.
public sealed class HelmetAccessoryEditor : MonoBehaviour
{
    private enum Tool { Move, Rotate }
    private enum Handle { None, X, Y, Z, Free }

    private const float HitPixels = 8f;
    private const float GizmoPixels = 90f;
    private const float TurnDegreesPerPixel = 0.4f;
    private const float ZoomPerNotch = 0.12f;   // as the inspect window
    private const int RingPoints = 64;
    private const float EdgeOnDot = 0.15f;  // ray nearly parallel to a ring's plane: use the tangent drag

    private static readonly Color[] AxisColors = [new(1f, 0.25f, 0.25f), new(0.35f, 1f, 0.35f), new(0.35f, 0.55f, 1f)];
    private static readonly Color HotColor = new(1f, 0.9f, 0.2f);
    private static readonly Handle[] Axes = [Handle.X, Handle.Y, Handle.Z];

    private static readonly int ZTestProp = Shader.PropertyToID("_ZTest");
    private static readonly int CullProp = Shader.PropertyToID("_Cull");
    private static readonly int ZWriteProp = Shader.PropertyToID("_ZWrite");

    private static HelmetAccessoryEditor? _instance;

    // ── Session ──────────────────────────────────────────────────────────────
    private InspectPreviews.Binding? _binding;
    private int _boundModelVersion;
    private readonly List<HelmetAccessoryFitter.Fittable> _fittables = new(8);
    private int _selected = -1;
    private int _selectedGeneration;
    private string? _selectedCanonical;  // survives model rebuilds
    private PreviewInputLayer? _input;
    private bool _ownZoom;

    private Tool _tool = Tool.Move;
    private Handle _hover, _drag;
    private Vector2 _lastMouse;

    // Rotate drag state
    private bool _rotateFallback;
    private Vector3 _rotateLast;
    private Vector2 _rotateTangent;
    private float _rotateRadiusPx = 1f;

    // Draft pose and the saved one it started from
    private AccessoryPose _draft = AccessoryPose.Identity;
    private AccessoryPose _committed = AccessoryPose.Identity;
    private bool _dirty;
    private int _draftVersion;
    private string _status = "";

    // ── View and cached gizmo geometry ───────────────────────────────────────
    private Camera? _camera;
    private Rect _view;
    private Vector3 _pivot;
    private readonly Vector3[] _axisWorld = new Vector3[3];
    private float _gizmoSize;
    private Vector2 _pivotScreen;
    private readonly Vector2[] _tips = new Vector2[3];
    private readonly Vector2[][] _rings = [new Vector2[RingPoints], new Vector2[RingPoints], new Vector2[RingPoints]];
    private bool _geometryValid;
    private Matrix4x4 _geoCamera, _geoProjection, _geoParent;
    private Vector3 _geoPivot;
    private Rect _geoView;
    private Tool _geoTool;

    // ── Panel ────────────────────────────────────────────────────────────────
    private Material? _lineMaterial;
    private GUIStyle? _boxStyle;
    private Rect _panelRect;
    private readonly string[] _fields = ["0", "0", "0", "0", "0", "0"];
    private int _fieldsVersion = -1;
    private static readonly string[] FieldNames = ["pos_x", "pos_y", "pos_z", "rot_x", "rot_y", "rot_z"];

    public static bool IsEditing => _instance && _instance!.enabled && _instance._binding != null;

    // ── Lifecycle ────────────────────────────────────────────────────────────

    public static void Install(GameObject host)
    {
        _instance = host.AddComponent<HelmetAccessoryEditor>();
        _instance.enabled = false;
    }

    // From Plugin.Update on the edit key.
    public static void Toggle()
    {
        if (!_instance) { return; }

        if (IsEditing)
        {
            _instance!.Stop("Closed.");
            return;
        }

        _instance!.TryStart();
    }

    // Prefixes of WeaponPreview.Rotate and .Zoom: while the editor is open, only the editor turns and zooms the
    // edited preview (TurnView, ZoomView). Every other preview works as normal.
    public static bool SuppressRotate(WeaponPreview preview)
    {
        return IsEditing && !_instance!._ownZoom && _instance._binding!.Preview == preview;
    }

    public static void OnBindingClosing(InspectPreviews.Binding binding)
    {
        if (IsEditing && _instance!._binding == binding) { _instance.Stop("Inspect window closed."); }
    }

    public static void OnModelReplaced(InspectPreviews.Binding binding)
    {
        if (IsEditing && _instance!._binding == binding) { _instance.Rebind(); }
    }

    private void TryStart()
    {
        var binding = InspectPreviews.Pick(UInput.mousePosition);

        if (binding == null)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Helmet accessories: open a helmet's inspect window first.");
            return;
        }

        if (!HelmetAccessoryFitter.IsHeadwear(binding.Item))
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Helmet accessories: the inspect window is not showing a helmet.");
            return;
        }

        if (!binding.Model)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Helmet accessories: the helmet model is still loading.");
            return;
        }

        if (!AccessoryPoseStore.IsLoaded)
        {
            Plugin.logger!.LogWarning("[WTT-CAG] Helmet accessories: the pose store did not load.");
            return;
        }

        _binding = binding;
        _selected = -1;
        _selectedCanonical = null;
        _tool = Tool.Move;
        _dirty = false;
        _status = AccessoryPoseStore.IsReadOnly ? "Pose file is from a newer version: saving is off." : "";
        enabled = true;
        _input = PreviewInputLayer.Cover(binding.Raw!, TurnView, ZoomView);

        CagLog.Info($"[WTT-CAG] Helmet accessories: editor started. Counters: {AccessoryFitStats.Snapshot()}");
        Rebind();
    }

    private void Stop(string reason)
    {
        EndDrag();

        if (_dirty) { Revert(); }

        if (_input) { Destroy(_input!.gameObject); }

        _input = null;
        _fittables.Clear();
        _binding = null;
        _camera = null;
        _selected = -1;
        _selectedCanonical = null;
        _geometryValid = false;
        enabled = false;

        CagLog.Info($"[WTT-CAG] Helmet accessories: editor stopped. {reason} Counters: {AccessoryFitStats.Snapshot()}");
    }

    private void TurnView(Vector2 delta)
    {
        var preview = _binding?.Preview;

        if (!preview || !preview!.Rotator || !preview.WeaponPreviewCamera || _drag != Handle.None) { return; }

        preview.Rotator.rotation = Quaternion.AngleAxis(-delta.x * TurnDegreesPerPixel, Vector3.up)
            * Quaternion.AngleAxis(delta.y * TurnDegreesPerPixel, preview.WeaponPreviewCamera.transform.right)
            * preview.Rotator.rotation;
        _geometryValid = false;
    }

    private void ZoomView(float scroll)
    {
        var preview = _binding?.Preview;

        if (!preview) { return; }

        _ownZoom = true;
        preview!.Zoom(scroll * ZoomPerNotch);
        _ownZoom = false;
        _geometryValid = false;
    }

    // (Re)collect the accessories of the bound model. Keeps the selection, the tool and an unsaved
    // draft across a rebuild when the same accessory is still there.
    private void Rebind()
    {
        EndDrag();

        var binding = _binding!;
        _boundModelVersion = binding.ModelVersion;

        if (!binding.Model)
        {
            _fittables.Clear();
            _selected = -1;
            return;
        }

        HelmetAccessoryFitter.CollectFittables(binding.Model!, binding.Item, _fittables);
        AccessoryFitStats.EditorRefreshes++;

        var keep = -1;

        for (var i = 0; i < _fittables.Count && _selectedCanonical != null; i++)
        {
            if (_fittables[i].Fitted.Key!.Canonical == _selectedCanonical)
            {
                keep = i;
                break;
            }
        }

        if (keep >= 0)
        {
            SelectIndex(keep, preserveDraft: _dirty);
            return;
        }

        if (_dirty && _selectedCanonical != null) { _status = "The accessory being edited is gone; unsaved changes dropped."; }

        _dirty = false;
        SelectIndex(_fittables.Count > 0 ? 0 : -1, preserveDraft: false);
    }

    private void SelectIndex(int index, bool preserveDraft)
    {
        _selected = index;
        _geometryValid = false;

        if (index < 0)
        {
            _selectedCanonical = null;
            return;
        }

        var target = _fittables[index];
        _selectedCanonical = target.Fitted.Key!.Canonical;
        _selectedGeneration = target.Fitted.Generation;

        _committed = AccessoryPoseStore.TryGet(target.Fitted.Key, out var saved) ? saved : AccessoryPose.Identity;

        if (!preserveDraft)
        {
            _draft = _committed;
            _dirty = false;
        }

        target.Fitted.Apply(_draft);
        _draftVersion++;
    }

    // ── Per frame (editing only) ─────────────────────────────────────────────

    private void Update()
    {
        if (!ValidateSession()) { return; }

        var mouse = (Vector2)UInput.mousePosition;
        var overPanel = _panelRect.Contains(new Vector2(mouse.x, Screen.height - mouse.y));

        if (GUIUtility.keyboardControl == 0)
        {
            if (UInput.GetKeyDown(KeyCode.R)) { EndDrag(); _tool = _tool == Tool.Move ? Tool.Rotate : Tool.Move; _geometryValid = false; }
            if (UInput.GetKeyDown(KeyCode.T)) { NextAccessory(); }
        }

        if (_selected < 0) { return; }

        UpdateGeometry();

        if (_drag == Handle.None)
        {
            _hover = overPanel || !_geometryValid ? Handle.None : HitTest(mouse);

            if (UInput.GetMouseButtonDown(0))
            {
                if (!overPanel && _hover != Handle.None) { BeginDrag(_hover, mouse); }
            }

            return;
        }

        if (!UInput.GetMouseButton(0))
        {
            EndDrag();
            return;
        }

        if (mouse == _lastMouse) { return; }

        if (_tool == Tool.Move) { DragMove(mouse); }
        else { DragRotate(mouse); }

        _lastMouse = mouse;
        ApplyDraft();
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused) { EndDrag(); }
    }

    private void OnDisable() => EndDrag();

    // Ends the session or recollects when anything it relies on went away or was reused.
    private bool ValidateSession()
    {
        var binding = _binding;

        if (binding == null || !binding.Alive)
        {
            Stop("Inspect window gone.");
            return false;
        }

        _camera = binding.Preview.WeaponPreviewCamera;

        if (!_camera || !binding.TryGetViewRect(out _view))
        {
            EndDrag();
            _geometryValid = false;
            return false;
        }

        if (binding.ModelVersion != _boundModelVersion || !binding.Model)
        {
            Rebind();
            return false;
        }

        if (_selected >= 0)
        {
            var target = _fittables[_selected];

            // Root destroyed, returned to the pool and reused, or recaptured for another item.
            if (!target.Root || !target.Fitted || !target.Fitted.Matches(target.Item) || target.Fitted.Generation != _selectedGeneration)
            {
                Rebind();
                return false;
            }
        }

        return true;
    }

    private void NextAccessory()
    {
        if (_fittables.Count == 0) { return; }

        if (_dirty)
        {
            _status = "Save or Cancel before switching accessory.";
            return;
        }

        EndDrag();
        SelectIndex((_selected + 1) % _fittables.Count, preserveDraft: false);
        _status = "";
    }

    // ── Draft / Save / Cancel / Reset ────────────────────────────────────────

    private void ApplyDraft()
    {
        if (_selected < 0) { return; }

        _fittables[_selected].Fitted.Apply(_draft);
        _dirty = true;
        _draftVersion++;
        _geometryValid = false;
    }

    private void SetDraft(AccessoryPose pose)
    {
        _draft = pose;
        ApplyDraft();
    }

    private void Save()
    {
        if (_selected < 0) { return; }

        var target = _fittables[_selected];
        var key = target.Fitted.Key!;

        if (AccessoryPoseStore.Commit(key, _draft, HelmetAccessoryFitter.ShortName(_binding!.Item), HelmetAccessoryFitter.ShortName(target.Item)))
        {
            _committed = _draft;
            _dirty = false;
            _status = "Saved.";
        }
        else
        {
            _status = "Save failed - see the BepInEx log. Your edit is still here.";
        }
    }

    private void Revert()
    {
        if (_selected >= 0 && _selected < _fittables.Count)
        {
            _draft = _committed;
            _fittables[_selected].Fitted.Apply(_draft);
        }

        _dirty = false;
        _draftVersion++;
        _geometryValid = false;
    }

    private void ResetPose()
    {
        if (_selected < 0) { return; }

        EndDrag();

        if (AccessoryPoseStore.Remove(_fittables[_selected].Fitted.Key!))
        {
            _committed = AccessoryPose.Identity;
            _draft = AccessoryPose.Identity;
            _fittables[_selected].Fitted.Apply(_draft);
            _dirty = false;
            _draftVersion++;
            _geometryValid = false;
            _status = "Reset to stock.";
        }
        else
        {
            _status = "Reset failed - see the BepInEx log.";
        }
    }

    // ── Dragging ─────────────────────────────────────────────────────────────

    private void BeginDrag(Handle handle, Vector2 mouse)
    {
        if (_tool == Tool.Rotate && _fittables[_selected].Fitted.SkipsRotation)
        {
            _status = "This part's rotation is driven by its hinge; only Move applies.";
            return;
        }

        _drag = handle;
        _lastMouse = mouse;

        if (_tool == Tool.Rotate) { BeginRotate(mouse); }
    }

    private void EndDrag()
    {
        _drag = Handle.None;
    }

    private void DragMove(Vector2 mouse)
    {
        var root = _fittables[_selected].Root;
        var depth = Depth(_pivot);
        Vector3 worldDelta;

        if (_drag == Handle.Free)
        {
            worldDelta = ScreenToWorld(mouse, depth) - ScreenToWorld(_lastMouse, depth);
        }
        else
        {
            // Mouse movement along the arrow as it appears on screen.
            var i = (int)_drag - 1;
            var direction = _tips[i] - _pivotScreen;

            if (direction.magnitude < 1f) { return; }  // arrow points straight at the camera

            var along = Vector2.Dot(mouse - _lastMouse, direction.normalized) / direction.magnitude * _gizmoSize;
            worldDelta = _axisWorld[i] * along;
        }

        var parent = root.parent;
        var local = parent ? parent.InverseTransformVector(worldDelta) : worldDelta;

        _draft = new AccessoryPose(_draft.PositionDelta + local, _draft.RotationDelta);
    }

    // Ray/plane angle about the ring's axis; tangent drag when the ring is nearly edge-on.
    private void BeginRotate(Vector2 mouse)
    {
        var i = (int)_drag - 1;
        var ray = MouseRay(mouse);

        _rotateFallback = Mathf.Abs(Vector3.Dot(ray.direction, _axisWorld[i])) < EdgeOnDot || !PlaneHit(ray, i, out _rotateLast);

        if (_rotateFallback) { SetTangent(i, mouse); }
    }

    private void DragRotate(Vector2 mouse)
    {
        var i = (int)_drag - 1;
        float degrees;

        if (!_rotateFallback)
        {
            var ray = MouseRay(mouse);

            if (Mathf.Abs(Vector3.Dot(ray.direction, _axisWorld[i])) < EdgeOnDot || !PlaneHit(ray, i, out var hit))
            {
                _rotateFallback = true;
                SetTangent(i, mouse);
                return;
            }

            degrees = Vector3.SignedAngle(_rotateLast, hit, _axisWorld[i]);
            _rotateLast = hit;
        }
        else
        {
            degrees = Vector2.Dot(mouse - _lastMouse, _rotateTangent) / Mathf.Max(_rotateRadiusPx, 1f) * Mathf.Rad2Deg;
        }

        if (Mathf.Abs(degrees) < 1e-4f) { return; }

        var localAxis = i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward;

        _draft = new AccessoryPose(_draft.PositionDelta, Quaternion.AngleAxis(degrees, localAxis) * _draft.RotationDelta);
    }

    // Unit vector from the pivot to where the ray meets the ring's plane.
    private bool PlaneHit(Ray ray, int axis, out Vector3 direction)
    {
        direction = default;

        var plane = new Plane(_axisWorld[axis], _pivot);

        if (!plane.Raycast(ray, out var distance)) { return false; }

        var offset = ray.GetPoint(distance) - _pivot;

        if (offset.sqrMagnitude < 1e-12f) { return false; }

        direction = offset.normalized;
        return true;
    }

    // Screen tangent of the ring at the point nearest the mouse, pointing the positive-angle way.
    private void SetTangent(int axis, Vector2 mouse)
    {
        var ring = _rings[axis];
        var best = 0;
        var bestDistance = float.MaxValue;

        for (var k = 0; k < RingPoints; k++)
        {
            var d = (ring[k] - mouse).sqrMagnitude;

            if (d < bestDistance) { bestDistance = d; best = k; }
        }

        var tangent = ring[(best + 1) % RingPoints] - ring[(best + RingPoints - 1) % RingPoints];

        _rotateTangent = tangent.sqrMagnitude > 1e-6f ? tangent.normalized : Vector2.right;
        _rotateRadiusPx = (ring[best] - _pivotScreen).magnitude;
    }

    // ── Geometry (recomputed only when the view, the target or the tool changes) ─

    private void UpdateGeometry()
    {
        if (!_camera)
        {
            _geometryValid = false;
            return;
        }

        var camera = _camera!;
        var root = _fittables[_selected].Root;
        var parent = root.parent;
        var parentMatrix = parent ? parent.localToWorldMatrix : Matrix4x4.identity;

        if (_geometryValid
            && _geoCamera == camera.worldToCameraMatrix
            && _geoProjection == camera.projectionMatrix
            && _geoParent == parentMatrix
            && _geoPivot == root.position
            && _geoView == _view
            && _geoTool == _tool)
        {
            return;
        }

        _geoCamera = camera.worldToCameraMatrix;
        _geoProjection = camera.projectionMatrix;
        _geoParent = parentMatrix;
        _geoPivot = root.position;
        _geoView = _view;
        _geoTool = _tool;

        _pivot = root.position;

        if (Depth(_pivot) <= 0f)
        {
            _geometryValid = false;
            return;
        }

        for (var i = 0; i < 3; i++)
        {
            var local = i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward;
            _axisWorld[i] = (parent ? parent.TransformDirection(local) : local).normalized;
        }

        _pivotScreen = WorldToScreen(_pivot);
        var depth = Depth(_pivot);
        _gizmoSize = Vector3.Distance(ScreenToWorld(_pivotScreen, depth), ScreenToWorld(_pivotScreen + Vector2.right * GizmoPixels, depth));

        for (var i = 0; i < 3; i++)
        {
            _tips[i] = WorldToScreen(_pivot + _axisWorld[i] * _gizmoSize);

            if (_tool != Tool.Rotate) { continue; }

            var axis = _axisWorld[i];
            var u = Vector3.Cross(axis, Mathf.Abs(Vector3.Dot(axis, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right).normalized;
            var v = Vector3.Cross(axis, u);
            var ring = _rings[i];

            for (var k = 0; k < RingPoints; k++)
            {
                var a = k * Mathf.PI * 2f / RingPoints;
                ring[k] = WorldToScreen(_pivot + (u * Mathf.Cos(a) + v * Mathf.Sin(a)) * _gizmoSize);
            }
        }

        _geometryValid = true;
    }

    private Handle HitTest(Vector2 mouse)
    {
        var best = Handle.None;
        var bestDistance = HitPixels;

        if (_tool == Tool.Move)
        {
            if (Mathf.Abs(mouse.x - _pivotScreen.x) <= HitPixels && Mathf.Abs(mouse.y - _pivotScreen.y) <= HitPixels) { return Handle.Free; }

            for (var i = 0; i < 3; i++)
            {
                var d = DistanceToSegment(mouse, _pivotScreen, _tips[i]);

                if (d < bestDistance) { bestDistance = d; best = Axes[i]; }
            }

            return best;
        }

        for (var i = 0; i < 3; i++)
        {
            var ring = _rings[i];

            for (var k = 0; k < RingPoints; k++)
            {
                var d = DistanceToSegment(mouse, ring[k], ring[(k + 1) % RingPoints]);

                if (d < bestDistance) { bestDistance = d; best = Axes[i]; }
            }
        }

        return best;
    }

    private float Depth(Vector3 world) => _camera!.WorldToViewportPoint(world).z;

    private Vector2 WorldToScreen(Vector3 world)
    {
        var vp = _camera!.WorldToViewportPoint(world);
        return new Vector2(_view.x + vp.x * _view.width, _view.y + vp.y * _view.height);
    }

    private Vector3 ScreenToWorld(Vector2 screen, float depth)
    {
        return _camera!.ViewportToWorldPoint(new Vector3((screen.x - _view.x) / _view.width, (screen.y - _view.y) / _view.height, depth));
    }

    private Ray MouseRay(Vector2 screen)
    {
        return _camera!.ViewportPointToRay(new Vector3((screen.x - _view.x) / _view.width, (screen.y - _view.y) / _view.height, 0f));
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var t = ab.sqrMagnitude > 0.0001f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
        return Vector2.Distance(p, a + ab * t);
    }

    private static float Wrap(float degrees) => Mathf.Repeat(degrees + 180f, 360f) - 180f;

    // ── Drawing ──────────────────────────────────────────────────────────────

    private void OnGUI()
    {
        if (_binding == null) { return; }

        DrawPanel();

        if (Event.current.type != EventType.Repaint || _selected < 0 || !_geometryValid || !EnsureLineMaterial()) { return; }

        _lineMaterial!.SetPass(0);
        GL.PushMatrix();
        GL.LoadPixelMatrix();
        GL.Begin(GL.LINES);

        if (_tool == Tool.Move)
        {
            for (var i = 0; i < 3; i++)
            {
                var color = HandleColor(Axes[i]);
                var tip = _tips[i];
                var direction = (tip - _pivotScreen).sqrMagnitude > 1f ? (tip - _pivotScreen).normalized : Vector2.up;
                var side = new Vector2(-direction.y, direction.x);

                Line(_pivotScreen, tip, color, 3);
                Line(tip, tip - direction * 12f + side * 6f, color, 3);
                Line(tip, tip - direction * 12f - side * 6f, color, 3);
            }

            Square(_pivotScreen, HitPixels, _drag == Handle.Free || _hover == Handle.Free ? HotColor : Color.white);
        }
        else
        {
            for (var i = 0; i < 3; i++)
            {
                var ring = _rings[i];
                var color = HandleColor(Axes[i]);

                for (var k = 0; k < RingPoints; k++) { Line(ring[k], ring[(k + 1) % RingPoints], color, 2); }
            }

            Square(_pivotScreen, 3f, Color.white);
        }

        GL.End();
        GL.PopMatrix();
    }

    private void DrawPanel()
    {
        _boxStyle ??= new GUIStyle(GUI.skin.box) { fontSize = 13, wordWrap = true };

        // Top-left corner of the preview image, in GUI coordinates (top-left origin).
        _panelRect = new Rect(_view.xMin + 8f, Screen.height - _view.yMax + 8f, 380f, 275f);

        GUILayout.BeginArea(_panelRect, _boxStyle);

        var key = KeyboardConfigSection.HelmetAccessoryEditKey?.Value.ToString() ?? "";
        GUILayout.Label($"HELMET ACCESSORIES - {(_tool == Tool.Move ? "MOVE" : "ROTATE")}   ({key} to exit)");
        GUILayout.Label("Right-drag turns the helmet, scroll zooms.");

        if (_selected < 0)
        {
            GUILayout.Label("No accessories on this helmet.");
            GUILayout.EndArea();
            return;
        }

        var target = _fittables[_selected];

        GUILayout.BeginHorizontal();
        GUI.enabled = !_dirty;
        if (GUILayout.Button("<", GUILayout.Width(28f))) { EndDrag(); SelectIndex((_selected + _fittables.Count - 1) % _fittables.Count, false); _status = ""; }
        if (GUILayout.Button(">", GUILayout.Width(28f))) { NextAccessory(); }
        GUI.enabled = true;
        GUILayout.Label($"[{_selected + 1}/{_fittables.Count}] {target.Label}");
        GUILayout.EndHorizontal();

        DrawFields(target.Fitted.SkipsRotation);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button(_tool == Tool.Move ? "Rotate (R)" : "Move (R)")) { EndDrag(); _tool = _tool == Tool.Move ? Tool.Rotate : Tool.Move; _geometryValid = false; }
        GUI.enabled = _dirty && !AccessoryPoseStore.IsReadOnly;
        if (GUILayout.Button("Save")) { Save(); }
        GUI.enabled = _dirty;
        if (GUILayout.Button("Cancel")) { Revert(); _status = "Changes discarded."; }
        GUI.enabled = !AccessoryPoseStore.IsReadOnly;
        if (GUILayout.Button("Reset")) { ResetPose(); }
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.Label(_dirty ? "Unsaved changes." + (_status.Length > 0 ? " " + _status : "") : _status);

        GUILayout.EndArea();
    }

    // Offsets as numbers: position in metres along the slot axes, rotation in degrees about them.
    private void DrawFields(bool positionOnly)
    {
        if (_fieldsVersion != _draftVersion && GUIUtility.keyboardControl == 0)
        {
            var p = _draft.PositionDelta;
            var e = _draft.RotationDelta.eulerAngles;

            _fields[0] = p.x.ToString("0.0000", CultureInfo.InvariantCulture);
            _fields[1] = p.y.ToString("0.0000", CultureInfo.InvariantCulture);
            _fields[2] = p.z.ToString("0.0000", CultureInfo.InvariantCulture);
            _fields[3] = Wrap(e.x).ToString("0.00", CultureInfo.InvariantCulture);
            _fields[4] = Wrap(e.y).ToString("0.00", CultureInfo.InvariantCulture);
            _fields[5] = Wrap(e.z).ToString("0.00", CultureInfo.InvariantCulture);
            _fieldsVersion = _draftVersion;
        }

        var changed = false;

        for (var row = 0; row < 2; row++)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(row == 0 ? "pos (m)" : "rot (deg)", GUILayout.Width(64f));

            for (var c = 0; c < 3; c++)
            {
                var i = row * 3 + c;

                GUI.enabled = row == 0 || !positionOnly;
                GUI.SetNextControlName(FieldNames[i]);

                var text = GUILayout.TextField(_fields[i], GUILayout.Width(90f));

                if (text != _fields[i])
                {
                    _fields[i] = text;
                    changed = true;
                }
            }

            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        if (positionOnly) { GUILayout.Label("Rotation is driven by a hinge on this part; position only."); }

        if (!changed) { return; }

        var values = new float[6];

        for (var i = 0; i < 6; i++)
        {
            if (!float.TryParse(_fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])) { return; }
        }

        if (!AccessoryPose.TryCreate(new Vector3(values[0], values[1], values[2]), Quaternion.Euler(values[3], values[4], values[5]), out var pose, out _)) { return; }

        _fieldsVersion = _draftVersion + 1;  // the text is already what the user typed
        SetDraft(pose);
    }

    private Color HandleColor(Handle handle)
    {
        return _drag == handle || (_drag == Handle.None && _hover == handle) ? HotColor : AxisColors[(int)handle - 1];
    }

    private static void Line(Vector2 a, Vector2 b, Color color, int thickness)
    {
        GL.Color(color);

        var normal = (b - a).sqrMagnitude > 0.0001f ? new Vector2(-(b - a).y, (b - a).x).normalized : Vector2.zero;

        for (var i = 0; i < thickness; i++)
        {
            var o = normal * (i - (thickness - 1) * 0.5f);
            GL.Vertex3(a.x + o.x, a.y + o.y, 0f);
            GL.Vertex3(b.x + o.x, b.y + o.y, 0f);
        }
    }

    private static void Square(Vector2 c, float half, Color color)
    {
        Vector2 a = c + new Vector2(-half, -half), b = c + new Vector2(half, -half), d = c + new Vector2(half, half), e = c + new Vector2(-half, half);
        Line(a, b, color, 2);
        Line(b, d, color, 2);
        Line(d, e, color, 2);
        Line(e, a, color, 2);
    }

    private bool EnsureLineMaterial()
    {
        if (_lineMaterial) { return true; }

        var shader = Shader.Find("Hidden/Internal-Colored");

        if (!shader) { return false; }

        _lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        _lineMaterial.SetInt(ZTestProp, (int)UnityEngine.Rendering.CompareFunction.Always);
        _lineMaterial.SetInt(CullProp, (int)UnityEngine.Rendering.CullMode.Off);
        _lineMaterial.SetInt(ZWriteProp, 0);
        return true;
    }

    private void OnDestroy()
    {
        if (_lineMaterial) { Destroy(_lineMaterial); }

        if (_instance == this) { _instance = null; }
    }
}
