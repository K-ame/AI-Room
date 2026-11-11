using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Packaging;
using AIRoom.Presentation;
using GLTFast;
using UniGLTF;
using UniVRM10;
using UnityEngine;
using VRM;

namespace AIRoom.Unity
{
    /// <summary>
    /// Presents the self character. A primitive body is created immediately as a fallback; when the
    /// package ships a VRM avatar this loads it and poses it from WorldSnapshot.Self (position,
    /// posture, gaze, anchor). VRM 0.x models authored facing -Z are turned to face +Z so the room's
    /// yaw convention applies unchanged. Nothing here writes back to the Host contract.
    /// </summary>
    public sealed class CharacterView : IDisposable
    {
        // The pelvis bone sits slightly above the actual seat contact; lift it so the mesh does not
        // sink into the chair.
        private const float SeatPelvisLift = 0.03f;
        // A go_to to an object that only carries a seat anchor lands on the seat centre in the
        // Core model, which would leave a standing body inside the furniture. The presentation
        // layer steps out of it toward the open side of the room instead.
        private const float StandApproachSide = 0.55f;

        // Lying rotates the avatar -90 degrees about X around its own origin (feet level), so the
        // body plane floats one back-thickness above the anchor. The VRM's back sits 0.127 m
        // behind the spine plane; lifting the origin slightly less than that rests the back on
        // the mattress with a little weight instead of hovering.
        private const float LyingBackOffset = 0.12f;

        // Furniture anchors sit inside the object (the bed anchor is the mattress centre). A
        // standing body walking straight to that point climbs onto the furniture, so travel
        // toward a sit/lie/lean anchor stops beside it and the pose itself moves onto the anchor.
        private const float LieApproachSide = 0.9f;
        private const float SitApproachSide = 0.45f;
        private const float LeanApproachSide = 0.5f;

        private readonly Transform _root;
        private readonly Transform _capsule;
        private readonly Transform _marker;
        private readonly Renderer _renderer;
        private readonly Material _material;
        private readonly Dictionary<Transform, Quaternion> _restPose = new Dictionary<Transform, Quaternion>();
        private Vector3 _target;
        private float _targetYaw;
        private bool _hasState;
        private string _posture = "standing";
        private float _walkPhase;
        private bool _walking;
        private float _walkBlend;
        private float _headTurn;

        // Eyes lead the head: a nearby target is tracked with the eyes alone, and micro-saccades
        // keep a held gaze from freezing. The posture rebuild resets the eye bones every frame,
        // so these offsets are deltas from rest and never accumulate.
        private float _eyeYaw;
        private float _eyePitch;

        // Where a seated body puts its hands. The package's verb decides: a work affordance at
        // the seat (desk_pc -> chair/seat) has a surface to rest on; any other seat is a lap.
        private bool _seatedWork;

        // Holds the hair chains out of the cushion while seated; created with the avatar.
        private HairSeatContact _hairSeat;

        // Seat half-width folded into by the hair. It is a property of the furniture and the
        // character's facing, so it is measured on arrival and reused while the anchor holds.
        private float _seatHalfWidth = 0.62f;
        private string _seatHalfWidthKey;
        private Vector3 _seatHalfWidthRight;

        // Ambient idle motion keeps a still character alive: breathing through the spine, a slow
        // weight shift and an arm sway. Angles stay small so they read as life, not a performance.
        private const float BreathPeriod = 4.8f;
        private const float SwayPeriod = 8.5f;
        private const float ShiftPeriod = 13.0f;
        private float _idleClock;

        private RuntimeGltfInstance _avatarInstance;
        private Transform _avatar;
        private Animator _animator;
        private Transform _hips;
        private float _hipHeight;
        private bool _hasAvatar;
        private string _avatarError;

        // ---- verb-bound clip playback (performance-layer.md) -----------------
        private const float ClipBlendSeconds = 0.25f;

        private ClipManifest _clipMap;
        private PerformanceSelector _performances;
        private string _packageDirectory;
        private string _avatarAsset;
        private readonly Dictionary<string, AnimationClip> _externalClips =
            new Dictionary<string, AnimationClip>(StringComparer.Ordinal);
        private readonly List<GltfImport> _clipImports = new List<GltfImport>();
        private readonly List<RuntimeGltfInstance> _clipVrmInstances = new List<RuntimeGltfInstance>();
        private readonly HashSet<string> _clipWarnings = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<BonePose> _blendFrom = new List<BonePose>();
        private readonly List<BonePose> _blendTo = new List<BonePose>();
        private AnimationClip _activeClip;
        private bool _clipActive;
        private bool _clipLoop;
        private float _clipTime;
        private float _clipBlend;
        private long _clipStartTicks;
        private string _clipPosture;

        // ---- facial layer (R-PF-11): blink, expression and the speaking mouth ----
        // VRM 0.x drives a BlendShapeProxy, VRM 1.0 an ExpressionController. Only one is present.
        // The face is driven from snapshot timestamps because emote and say are zero-second
        // segments: Current.Segment is almost never the emote/say when a 4 Hz client looks.
        private VRMBlendShapeProxy _vrm0Face;
        private Vrm10Instance _vrm10Face;
        // Fallback for avatars whose morph set exists but whose VRM expression declaration is
        // empty (see RawFaceRig). Only one of the three face drivers is non-null.
        private RawFaceRig _rawFace;
        // The model's own custom channels, keyed case-insensitively. BlendShapeKey and
        // ExpressionKey compare custom names ordinally, so a model that names its channel
        // "Surprised" would silently miss the "surprised" preset without this lookup.
        private readonly Dictionary<string, BlendShapeKey> _vrm0CustomKeys =
            new Dictionary<string, BlendShapeKey>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ExpressionKey> _vrm10CustomKeys =
            new Dictionary<string, ExpressionKey>(StringComparer.OrdinalIgnoreCase);
        private readonly List<KeyValuePair<BlendShapeKey, float>> _vrm0FaceValues =
            new List<KeyValuePair<BlendShapeKey, float>>(6);
        private float _faceClock;
        private float _faceNextBlinkAt;
        private int _faceBlinkIndex;
        private float _faceBlinkStart = -1f;
        private string _faceActive;
        private float _faceWeight;
        private string _faceFading;
        private float _faceFadingWeight;
        private string _faceHoldName;
        private float _faceHoldWeight = 1f;
        private float _faceHoldUntil;
        private DateTime? _faceSeenEmotionAt;
        private DateTime? _faceSeenSayAt;
        private bool _faceSeenInitialized;
        private float _faceSpeakStart;
        private float _faceSpeakUntil;

        private sealed class BonePose
        {
            public Transform Transform;
            public Quaternion Rotation;
            public Vector3 Position;
        }

        private readonly AIRoom.Core.SceneCharacterGrade _grade;

        public CharacterView(Transform parent, AIRoom.Core.SceneCharacterGrade grade = null)
        {
            _grade = grade;
            var root = new GameObject("Character");
            root.transform.SetParent(parent, false);
            _root = root.transform;

            GameObject capsule = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            capsule.name = "Body";
            Collider collider = capsule.GetComponent<Collider>();
            if (collider != null) UnityEngine.Object.Destroy(collider);
            capsule.transform.SetParent(_root, false);
            _capsule = capsule.transform;
            _renderer = capsule.GetComponent<Renderer>();
            _material = MaterialLibrary.CreateLit("AIRoomCharacter", new Color(0.36f, 0.68f, 0.66f), 0.4f, 0f);
            if (_material != null) _renderer.sharedMaterial = _material;

            GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            marker.name = "Face";
            Collider markerCollider = marker.GetComponent<Collider>();
            if (markerCollider != null) UnityEngine.Object.Destroy(markerCollider);
            marker.transform.SetParent(_root, false);
            marker.transform.localScale = Vector3.one * 0.16f;
            _marker = marker.transform;
            var markerRenderer = marker.GetComponent<Renderer>();
            var markerMaterial = MaterialLibrary.CreateLit("AIRoomCharacterFace", new Color(0.95f, 0.86f, 0.7f), 0.5f, 0f);
            if (markerMaterial != null) markerRenderer.sharedMaterial = markerMaterial;

            ApplyPosture("standing", 1f);
        }

        public Transform Root
        {
            get { return _root; }
        }

        /// <summary>Head position used by the playback camera's depth of field.</summary>
        public Vector3 FocusPoint
        {
            get
            {
                if (_animator != null)
                {
                    Transform head = _animator.GetBoneTransform(HumanBodyBones.Head);
                    if (head != null) return head.position;
                }
                return _root != null ? _root.position + Vector3.up * 1.1f : Vector3.zero;
            }
        }

        public bool HasState
        {
            get { return _hasState; }
        }

        public bool HasAvatar
        {
            get { return _hasAvatar; }
        }

        public string AvatarError
        {
            get { return _avatarError; }
        }

        /// <summary>
        /// Loads a VRM 0.x avatar and hides the primitive fallback. Returns false (and keeps the
        /// fallback visible) when the file cannot be loaded; a bad avatar must not stop playback.
        /// </summary>
        public async Task<bool> TryLoadAvatarAsync(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

            RuntimeGltfInstance instance = null;
            try
            {
                // MToon is imported through our URP-compatible shader. Without it the avatar is
                // still usable, but it falls back to unlit/pbr materials and loses the authored
                // toon shading; warn once so a stripped shader does not look like an asset bug.
                Shader mtoonShader = Shader.Find(AirRoomVrmMaterialGenerator.MToonShaderName);
                if (mtoonShader == null)
                    Debug.LogWarning("[AIRoom] avatar: " + AirRoomVrmMaterialGenerator.MToonShaderName +
                                     " is missing; MToon materials will fall back to unlit/pbr.");

                AvatarFormat format = VrmFormat.Detect(path);
                if (format == AvatarFormat.Vrm1)
                {
                    instance = await LoadVrm10Async(path, mtoonShader);
                }
                else
                {
                    if (format == AvatarFormat.Unknown)
                        Debug.LogWarning("[AIRoom] avatar: VRM generation not detected; " +
                                         "loading with the VRM 0.x loader.");
                    // loadAnimation must be requested explicitly: VrmUtility defaults it to false
                    // and drops every glTF animation from the avatar before we can sample it.
                    instance = await VrmUtility.LoadAsync(path, new RuntimeOnlyAwaitCaller(),
                        materialGeneratorCallback: vrm => new AirRoomVrmMaterialGenerator(vrm, mtoonShader),
                        loadAnimation: true);
                }

                instance.ShowMeshes();
                instance.EnableUpdateWhenOffscreen();
                DisableAutoAnimation(instance);

                GameObject avatar = instance.Root;
                avatar.transform.SetParent(_root, false);
                avatar.transform.localPosition = Vector3.zero;
                // Both VRM generations face +Z once UniVRM has converted them into Unity's
                // left-handed space; the posture frame below is the authority for rotation.
                avatar.transform.localRotation = Quaternion.identity;

                Animator animator = avatar.GetComponent<Animator>();
                Transform hips = animator != null ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
                if (animator == null || hips == null)
                    throw new InvalidOperationException(PlayerText.T("player.error.vrmNoHumanoid"));

                _avatarInstance = instance;
                _avatar = avatar.transform;
                _animator = animator;
                _hips = hips;
                _hipHeight = hips.position.y - _root.position.y;
                CaptureRestPose();
                CharacterLook.Apply(instance.Materials, _grade);
                ReportAvatarMaterials(instance);
                BindFace(avatar);
                // Spring bones are simulated by UniVRM after our update; this component runs
                // after that pass and folds the hair onto the seat plane when seated.
                _hairSeat = avatar.AddComponent<HairSeatContact>();
                _hairSeat.Bind(avatar.transform);

                _capsule.gameObject.SetActive(false);
                _marker.gameObject.SetActive(false);
                _hasAvatar = true;
                _avatarError = null;
                ApplyAvatarPosture();

                Debug.Log("[AIRoom] avatar loaded: " + Path.GetFileName(path) +
                          " format=" + format +
                          " hipHeight=" + _hipHeight.ToString("0.000") +
                          " renderers=" + instance.Renderers.Count +
                          " clips=" + DescribeClips(instance));
                return true;
            }
            catch (Exception ex)
            {
                _avatarError = ex.Message;
                Debug.LogWarning("[AIRoom] avatar failed: " + ex);
                if (instance != null) UnityEngine.Object.Destroy(instance.Root);
                _avatarInstance = null;
                _avatar = null;
                _animator = null;
                _hips = null;
                _hasAvatar = false;
                _vrm0Face = null;
                _vrm10Face = null;
                _rawFace = null;
                _hairSeat = null;
                _vrm0CustomKeys.Clear();
                _vrm10CustomKeys.Clear();
                return false;
            }
        }

        /// <summary>
        /// Loads a VRM 1.0 avatar through UniVRM's VRM10 importer. Migration from 0.x is disabled
        /// because those files keep the VRM 0.x path; the returned Vrm10Instance owns the same
        /// RuntimeGltfInstance component as the 0.x importer, so the rest of the view can treat
        /// both generations identically. Spring bones and VRM10 constraints are driven by the
        /// Vrm10Instance component attached to the root.
        /// </summary>
        private static async Task<RuntimeGltfInstance> LoadVrm10Async(string path, Shader mtoonShader)
        {
            Vrm10Instance vrm10 = await Vrm10.LoadPathAsync(
                path,
                canLoadVrm0X: false,
                controlRigGenerationOption: ControlRigGenerationOption.None,
                showMeshes: true,
                awaitCaller: new RuntimeOnlyAwaitCaller(),
                materialGenerator: new AirRoomVrm10MaterialGenerator(mtoonShader));
            if (vrm10 == null)
                throw new InvalidDataException("VRM 1.0 importer returned no instance");

            RuntimeGltfInstance instance = vrm10.GetComponent<RuntimeGltfInstance>();
            if (instance != null) return instance;
            UnityEngine.Object.Destroy(vrm10.gameObject);
            throw new InvalidDataException("VRM 1.0 importer returned no runtime glTF instance");
        }

        /// <summary>
        /// Prepares verb-bound body clips: the package clip map resolves performance ids to an asset and
        /// an animation name. Clips living on the avatar itself are used in place; every other referenced
        /// asset is imported once and kept alive for the player's lifetime.
        /// </summary>
        public async Task PrepareClipsAsync(ClipManifest clips, RoomDefinition room, string packageDirectory,
            string avatarPath)
        {
            _clipMap = clips;
            _performances = new PerformanceSelector(room);
            _packageDirectory = packageDirectory;
            _avatarAsset = RelativeAsset(packageDirectory, avatarPath);
            if (clips == null || room == null || string.IsNullOrEmpty(packageDirectory)) return;

            var assets = new List<string>();
            foreach (PerformanceDef performance in room.Performances ?? new List<PerformanceDef>())
            {
                string id = performance == null || performance.Body == null ? null : performance.Body.Clip;
                if (string.IsNullOrEmpty(id)) continue;
                PackageClipDef def = clips.Find(id);
                if (def == null)
                {
                    WarnClip("missing:" + id, "performance body clip is not in clips.airoom.json: " + id);
                    continue;
                }
                if (string.IsNullOrEmpty(def.Asset) || string.IsNullOrEmpty(def.Animation)) continue;
                if (IsAvatarAsset(def.Asset)) continue;
                if (!assets.Contains(def.Asset)) assets.Add(def.Asset);
            }

            foreach (string asset in assets)
            {
                try
                {
                    await LoadClipAssetAsync(asset);
                }
                catch (Exception ex)
                {
                    WarnClip("asset:" + asset,
                        "clip asset could not be loaded: " + asset + " (" + ex.Message + ")");
                }
            }
            if (assets.Count > 0)
                Debug.Log("[AIRoom] clips: " + _externalClips.Count + " animation(s) from " + assets.Count +
                          " external asset(s)");
        }

        private async Task LoadClipAssetAsync(string asset)
        {
            if (!ScenePaths.IsSafeClip(asset))
                throw new InvalidDataException("unsafe clip asset path: " + asset);

            string fullPath = Path.Combine(_packageDirectory, asset.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("asset is missing", asset);

            string extension = Path.GetExtension(fullPath);
            if (string.Equals(extension, ".vrm", StringComparison.OrdinalIgnoreCase))
            {
                RuntimeGltfInstance instance = await VrmUtility.LoadAsync(fullPath, new RuntimeOnlyAwaitCaller(),
                    loadAnimation: true);
                if (instance == null || instance.Root == null)
                    throw new InvalidDataException("VRM could not be loaded");
                // The instance only keeps clips alive; it must never be rendered or evaluated.
                instance.Root.SetActive(false);
                _clipVrmInstances.Add(instance);
                foreach (AnimationClip clip in instance.AnimationClips)
                {
                    if (clip == null) continue;
                    clip.legacy = true; // SampleAnimation only evaluates legacy clips
                    _externalClips[ClipKey(asset, clip.name)] = clip;
                }
                return;
            }

            if (!string.Equals(extension, ".glb", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(extension, ".gltf", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("unsupported clip asset type: " + extension);

            var import = new GltfImport();
            try
            {
                string directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(directory) &&
                    !directory.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
                    directory += Path.DirectorySeparatorChar;
                var baseUri = new Uri(directory ?? string.Empty);
                if (!await import.LoadFile(fullPath, baseUri))
                    throw new InvalidDataException("glTF could not be read");
                _clipImports.Add(import);
                foreach (AnimationClip clip in import.GetAnimationClips())
                {
                    if (clip == null) continue;
                    clip.legacy = true; // SampleAnimation only evaluates legacy clips
                    _externalClips[ClipKey(asset, clip.name)] = clip;
                }
            }
            catch
            {
                import.Dispose();
                throw;
            }
        }

        private AnimationClip ResolveClip(string id)
        {
            if (_clipMap == null || string.IsNullOrEmpty(id) || !_hasAvatar) return null;
            PackageClipDef def = _clipMap.Find(id);
            if (def == null)
            {
                WarnClip("missing:" + id, "performance references an unknown clip id: " + id);
                return null;
            }

            if (IsAvatarAsset(def.Asset))
            {
                AnimationClip own = FindAvatarClip(def.Animation);
                if (own == null)
                    WarnClip("avatar:" + id,
                        "the avatar has no animation named '" + def.Animation + "' (clip " + id + ")");
                return own;
            }

            AnimationClip external;
            if (_externalClips.TryGetValue(ClipKey(def.Asset, def.Animation), out external)) return external;
            WarnClip("external:" + id,
                "clip " + id + " is not available: " + def.Asset + " / " + def.Animation);
            return null;
        }

        private AnimationClip FindAvatarClip(string animation)
        {
            RuntimeGltfInstance instance = _avatarInstance;
            if (instance == null || instance.AnimationClips == null) return null;
            AnimationClip found = null;
            foreach (AnimationClip clip in instance.AnimationClips)
                if (clip != null && string.Equals(clip.name, animation, StringComparison.Ordinal)) { found = clip; break; }
            if (found == null)
                foreach (AnimationClip clip in instance.AnimationClips)
                    if (clip != null && string.Equals(clip.name, animation, StringComparison.OrdinalIgnoreCase)) { found = clip; break; }
            if (found != null) found.legacy = true; // SampleAnimation only evaluates legacy clips
            return found;
        }

        private bool IsAvatarAsset(string asset)
        {
            return !string.IsNullOrEmpty(_avatarAsset) && SameAsset(asset, _avatarAsset);
        }

        private static bool SameAsset(string left, string right)
        {
            return string.Equals(NormalizeAsset(left), NormalizeAsset(right), StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeAsset(string asset)
        {
            if (string.IsNullOrEmpty(asset)) return string.Empty;
            string normalized = asset.Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized.Substring(2);
            return normalized;
        }

        private static string RelativeAsset(string root, string path)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return null;
            return Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path)).Replace('\\', '/');
        }

        private static string ClipKey(string asset, string animation)
        {
            return NormalizeAsset(asset) + "\n" + animation;
        }

        private static void DisableAutoAnimation(RuntimeGltfInstance instance)
        {
            // ImporterContext attaches an Animation component that auto-plays the first clip. The
            // pose belongs to this view, so nothing may play on its own.
            foreach (Animation animation in instance.Root.GetComponents<Animation>())
            {
                if (animation == null) continue;
                animation.playAutomatically = false;
                animation.Stop();
            }
        }

        private static string DescribeClips(RuntimeGltfInstance instance)
        {
            if (instance == null || instance.AnimationClips == null) return "0";
            var names = new List<string>();
            foreach (AnimationClip clip in instance.AnimationClips)
                if (clip != null) names.Add(clip.name);
            return names.Count + (names.Count == 0 ? "" : " (" + string.Join(", ", names) + ")");
        }

        private void WarnClip(string key, string message)
        {
            if (_clipWarnings.Add(key)) Debug.LogWarning("[AIRoom] clips: " + message);
        }

        public void Apply(WorldSnapshot snapshot, RoomDefinition room, SceneBuildResult scene,
            RoomCameraRig cameras, float deltaTime, bool snap)
        {
            if (snapshot == null || snapshot.Self == null) return;
            SelfState self = snapshot.Self;

            Vector3 position;
            float yaw;
            Vector3 gazeTarget;
            bool hasGaze;
            ResolvePose(self, room, scene, cameras, out position, out yaw, out gazeTarget, out hasGaze);
            _target = position;
            _targetYaw = yaw;

            // A travel segment carries its own destination but the world deliberately keeps
            // Self.Pos at the source until the walk finishes (Core is engine-independent). The
            // body layer therefore has to walk that segment itself: interpolate over the
            // remaining segment time instead of waiting for the jump at the end.
            ActiveSegment current = snapshot.Current;
            // The running segment's verb tells the seated body whether a work surface is in
            // front of it (desk_pc's work) or whether the hands belong on its lap.
            _seatedWork = current != null && current.Segment != null &&
                          string.Equals(current.Segment.Verb, "work", StringComparison.OrdinalIgnoreCase);
            Segment travel = current != null ? current.Segment : null;
            bool traveling = travel != null &&
                             string.Equals(travel.Kind, SegKinds.Travel, StringComparison.Ordinal) &&
                             current.End > snapshot.Cursor;

            Vector3 travelTarget = Vector3.zero;
            float travelYaw = 0f;
            string travelAnchorPose = null;
            bool hasTravelTarget = traveling &&
                ResolveTravelDestination(travel, room, scene, out travelTarget, out travelYaw,
                    out travelAnchorPose);
            if (hasTravelTarget)
            {
                // A sit/lie/lean anchor is inside the furniture; stop beside it instead of
                // climbing onto the mattress. The pose itself still resolves to the anchor when
                // the segment ends, so Core state is untouched. A go_to that stays standing
                // steps out toward the room instead of standing on the seat.
                if (!IsSeatPose(travel.ToPosture) && IsSeatPose(travelAnchorPose))
                {
                    if (TryStandPoint(travelTarget, room, out Vector3 standPoint))
                        travelTarget = standPoint;
                }
                else if (TryApproachPoint(travelTarget, travelYaw, travel.ToPosture, position, out Vector3 approach))
                    travelTarget = approach;
                travelTarget.y = 0f; // walk on the floor; the anchor height applies on arrival
                if (float.IsNaN(travelYaw)) travelYaw = YawTo(position, travelTarget);
            }

            // While walking the body faces where it is going, not where the destination object
            // is oriented: a bed facing the camera would otherwise make the avatar sidestep
            // across the room. On arrival the pose yaw (anchor facing) takes over.
            float walkYaw = hasTravelTarget ? YawTo(position, travelTarget) : travelYaw;

            bool first = !_hasState || snap;
            float walkSpeed = 0f;
            if (first)
            {
                if (hasTravelTarget)
                {
                    // Opening the player mid-walk shows where the body actually is, not at the
                    // anchor it left minutes ago.
                    float fraction = 1f;
                    double total = (current.End - current.Start).TotalSeconds;
                    if (total > 0.001)
                        fraction = Mathf.Clamp01((float)((snapshot.Cursor - current.Start).TotalSeconds / total));
                    Vector3 start = position;
                    start.y = 0f;
                    _root.position = Vector3.Lerp(start, travelTarget, fraction);
                    _root.rotation = Quaternion.Euler(0f, walkYaw, 0f);
                }
                else
                {
                    _root.position = position;
                    _root.rotation = Quaternion.Euler(0f, yaw, 0f);
                }
                _walkPhase = 0f;
            }
            else if (hasTravelTarget)
            {
                Vector3 from = _root.position;
                float remaining = Mathf.Max(0.05f, (float)(current.End - snapshot.Cursor).TotalSeconds);
                float needed = Vector3.Distance(from, travelTarget) / remaining;
                walkSpeed = Mathf.Clamp(needed, 0.35f, 2.4f);
                _root.position = Vector3.MoveTowards(from, travelTarget, walkSpeed * Mathf.Max(0f, deltaTime));
                _root.rotation = Quaternion.RotateTowards(_root.rotation,
                    Quaternion.Euler(0f, walkYaw, 0f), 220f * Mathf.Max(0f, deltaTime));
            }
            else
            {
                float t = 1f - Mathf.Exp(-6f * Mathf.Max(0f, deltaTime));
                _root.position = Vector3.Lerp(_root.position, position, t);
                _root.rotation = Quaternion.Slerp(_root.rotation, Quaternion.Euler(0f, yaw, 0f), t);
            }

            _hasState = true;

            // While a travel segment is running the logical posture is still the old one (the
            // pose effect is applied on arrival), but the body should visibly be on its feet.
            bool walking = traveling && hasTravelTarget && !first && deltaTime > 0.0001f &&
                           Vector3.Distance(_root.position, travelTarget) > 0.04f;
            string posture = traveling
                ? "standing"
                : (string.IsNullOrEmpty(self.Posture) ? "standing" : self.Posture);

            // Seated hair must fold onto the cushion before the frame is drawn. The seat surface
            // is approximated by the anchor height (the pelvis lift puts the body just above it);
            // the radius covers the cushion under and around the character, so a tail that hangs
            // past the front edge is still free to fall.
            if (_hairSeat != null)
            {
                bool seated = string.Equals(posture, "sitting", StringComparison.OrdinalIgnoreCase);
                Vector3 right = _avatar != null ? _avatar.right : _root.right;
                float radius = _seatHalfWidth;
                if (seated)
                {
                    string key = self.AnchorKey ?? string.Empty;
                    if (!string.Equals(key, _seatHalfWidthKey, StringComparison.Ordinal) ||
                        Vector3.Dot(right, _seatHalfWidthRight) < 0.9999f)
                    {
                        ResolveAnchor(self.AnchorKey, room, out ObjectDef seatObject, out _);
                        _seatHalfWidth = SeatHalfWidth(seatObject, scene, right);
                        _seatHalfWidthKey = key;
                        _seatHalfWidthRight = right;
                        radius = _seatHalfWidth;
                    }
                }
                else
                {
                    // Standing frees the next seat to be measured on arrival.
                    _seatHalfWidthKey = null;
                }
                _hairSeat.SetSeat(seated, _root.position, right, _root.position.y + 0.01f, radius);
            }

            // A verb-bound body clip replaces the procedural pose while its segment runs. Travel
            // always keeps the procedural walk; without a matching performance the old pose remains.
            PerformanceDef performance = walking || traveling ? null : ResolvePerformance(current, self);
            AnimationClip clip = performance == null || performance.Body == null
                ? null
                : ResolveClip(performance.Body.Clip);

            if (clip != null)
            {
                PlayClip(clip, performance.Body.Loop == true, current, snapshot, posture, deltaTime);
            }
            else
            {
                if (_clipActive) EndClip();
                if (walking)
                {
                    if (!_walking)
                    {
                        _walking = true;
                        SetPosture("standing");
                    }
                    _walkBlend = Mathf.MoveTowards(_walkBlend, 1f, deltaTime / 0.12f);
                    _walkPhase += Mathf.Clamp(walkSpeed, 0.6f, 2.2f) * deltaTime * 4.6f;
                    if (_walkPhase > Mathf.PI * 2f) _walkPhase %= Mathf.PI * 2f;
                    if (_hasAvatar) ApplyWalkPose(_walkPhase, _walkBlend);
                }
                else
                {
                    // Stopping mid-stride would snap the legs back to a straight stand. Keep
                    // running the walk pose for a few frames while its amplitude falls away,
                    // but never into a seat: there the seated pose owns the legs.
                    bool settling = _walkBlend > 0.001f && _hasAvatar &&
                                    string.Equals(posture, "standing", StringComparison.OrdinalIgnoreCase);
                    if (_walking)
                    {
                        _walking = false;
                        if (_hasAvatar && !settling) ApplyAvatarPosture();
                    }
                    if (!string.Equals(posture, _posture, StringComparison.Ordinal))
                        SetPosture(posture);
                    if (settling && string.Equals(_posture, "standing", StringComparison.OrdinalIgnoreCase))
                    {
                        _walkBlend = Mathf.MoveTowards(_walkBlend, 0f, deltaTime * 4.5f);
                        ApplyWalkPose(_walkPhase, _walkBlend);
                    }
                    else
                    {
                        _walkBlend = 0f;
                        if (_hasAvatar)
                        {
                            _idleClock += Mathf.Clamp(deltaTime, 0f, 0.1f);
                            ApplyIdleMotion(_idleClock, posture);
                        }
                    }
                }
            }

            // Gaze turns the head, not the whole body: a seated character keeps facing the desk
            // and only glances at the observer. Turning the body with the camera made the avatar
            // sit with its back to the furniture. In clip mode the head starts from the clip pose
            // instead of the rest pose, so authored head motion is preserved.
            UpdateHeadLook(gazeTarget, hasGaze, !_clipActive, deltaTime);

            // The face is independent of the body layer: it keeps blinking while a clip plays and
            // reacts to zero-second emote/say segments through snapshot timestamps (R-PF-11).
            ApplyFace(performance, self, deltaTime);
        }

        // -----------------------------------------------------------------
        // Facial layer (R-PF-11)
        // -----------------------------------------------------------------

        /// <summary>Finds the generation-specific expression controller on a freshly loaded avatar.</summary>
        private void BindFace(GameObject avatar)
        {
            _vrm0Face = avatar.GetComponent<VRMBlendShapeProxy>();
            if (_vrm0Face == null) _vrm0Face = avatar.GetComponentInChildren<VRMBlendShapeProxy>(true);
            _vrm10Face = avatar.GetComponent<Vrm10Instance>();
            if (_vrm10Face == null) _vrm10Face = avatar.GetComponentInChildren<Vrm10Instance>(true);

            _vrm0CustomKeys.Clear();
            if (_vrm0Face != null && _vrm0Face.BlendShapeAvatar != null)
            {
                foreach (BlendShapeClip clip in _vrm0Face.BlendShapeAvatar.Clips)
                {
                    if (clip != null && clip.Preset == BlendShapePreset.Unknown &&
                        !string.IsNullOrEmpty(clip.BlendShapeName))
                        _vrm0CustomKeys[clip.BlendShapeName] = BlendShapeKey.CreateFromClip(clip);
                }
            }
            _vrm10CustomKeys.Clear();
            if (_vrm10Face != null && _vrm10Face.Runtime != null &&
                _vrm10Face.Runtime.Expression != null)
            {
                foreach (ExpressionKey key in _vrm10Face.Runtime.Expression.ExpressionKeys)
                {
                    if (key.Preset == ExpressionPreset.custom)
                        _vrm10CustomKeys[key.Name] = key;
                }
            }

            // A VRM asset can carry the morph targets while declaring zero expression groups
            // (legacy rips). The proxy then exists but every preset is a no-op, so the face
            // would stay frozen with no warning. Only fall back when the declared controller
            // has nothing of its own: a proper expression set always wins.
            // UniVRM always seeds the 0.x proxy with one default preset clip per expression, even
            // when the asset declared no groups. Those clips carry no bindings, so counting the
            // clips would report a working face while every preset is a no-op. Count bindings.
            int declared = 0;
            if (_vrm0Face != null && _vrm0Face.BlendShapeAvatar != null)
            {
                foreach (BlendShapeClip faceClip in _vrm0Face.BlendShapeAvatar.Clips)
                {
                    if (faceClip == null) continue;
                    if ((faceClip.Values != null && faceClip.Values.Length > 0) ||
                        (faceClip.MaterialValues != null && faceClip.MaterialValues.Length > 0))
                        declared++;
                }
            }
            if (_vrm10Face != null && _vrm10Face.Runtime != null &&
                _vrm10Face.Runtime.Expression != null)
                declared += _vrm10Face.Runtime.Expression.ExpressionKeys.Count;
            _rawFace = declared == 0 ? RawFaceRig.Build(avatar) : null;

            _faceClock = 0f;
            _faceBlinkStart = -1f;
            _faceBlinkIndex = 0;
            _faceNextBlinkAt = 1.0f + (float)FacialExpressionMapper.BlinkInterval(0);
            _faceActive = null;
            _faceWeight = 0f;
            _faceFading = null;
            _faceFadingWeight = 0f;
            _faceHoldName = null;
            _faceHoldWeight = 1f;
            _faceHoldUntil = 0f;
            _faceSpeakStart = 0f;
            _faceSpeakUntil = 0f;
            _faceSeenEmotionAt = null;
            _faceSeenSayAt = null;
            _faceSeenInitialized = false;
            _headTurn = 0f;

            if (_vrm0Face == null && _vrm10Face == null && _rawFace == null)
                Debug.Log("[AIRoom] avatar has no VRM expression controller; facial motion is disabled.");
        }

        /// <summary>
        /// Drives the face each frame: a deterministic blink, the expression bound to the running
        /// performance (or a recent emote), and a procedural speaking mouth from the last say.
        /// Timing comes from FacialExpressionMapper so the player and its tests share one definition.
        /// </summary>
        private void ApplyFace(PerformanceDef performance, SelfState self, float deltaTime)
        {
            if (!_hasAvatar || (_vrm0Face == null && _vrm10Face == null && _rawFace == null)) return;

            float dt = Mathf.Clamp(deltaTime, 0f, 0.1f);
            _faceClock += dt;

            if (!_faceSeenInitialized)
            {
                // Opening the player after the fact must not replay an old emote or say.
                _faceSeenInitialized = true;
                _faceSeenEmotionAt = self.LastEmotionAt;
                _faceSeenSayAt = self.LastSayAt;
            }
            else
            {
                if (self.LastEmotionAt.HasValue && self.LastEmotionAt != _faceSeenEmotionAt)
                {
                    _faceSeenEmotionAt = self.LastEmotionAt;
                    string mapped = FacialExpressionMapper.FromEmotion(self.LastEmotion);
                    if (mapped != null)
                    {
                        _faceHoldName = mapped;
                        _faceHoldWeight = self.LastEmotionIntensity.HasValue
                            ? Mathf.Clamp01((float)self.LastEmotionIntensity.Value)
                            : (float)FacialExpressionMapper.DefaultEmoteWeight;
                        _faceHoldUntil = _faceClock + (float)FacialExpressionMapper.EmoteHoldSeconds;
                        Debug.Log("[AIRoom] face emote: " + mapped + " weight=" +
                                  _faceHoldWeight.ToString("0.00") + " source=" + self.LastEmotion);
                    }
                }

                if (self.LastSayAt.HasValue && self.LastSayAt != _faceSeenSayAt)
                {
                    _faceSeenSayAt = self.LastSayAt;
                    if (!string.IsNullOrEmpty(self.LastSayText))
                    {
                        _faceSpeakStart = _faceClock;
                        _faceSpeakUntil = _faceClock + (float)FacialExpressionMapper.SpeakSeconds(self.LastSayText);
                    }
                }
            }

            // Priority: the performance binding while its segment runs, else a recent emote,
            // else the face relaxes to neutral. Blink and mouth are layered on top independently.
            string target = null;
            float targetWeight = 0f;
            PerformanceExpressionDef binding = performance == null ? null : performance.Expression;
            if (binding != null && !string.IsNullOrWhiteSpace(binding.Name) &&
                (!binding.Weight.HasValue || binding.Weight.Value > 0.0))
            {
                target = FacialExpressionMapper.Canonical(binding.Name);
                targetWeight = binding.Weight.HasValue
                    ? Mathf.Clamp01((float)binding.Weight.Value)
                    : 1f;
            }
            else if (_faceHoldName != null && _faceClock < _faceHoldUntil)
            {
                target = _faceHoldName;
                targetWeight = _faceHoldWeight;
            }

            BlendFace(target, targetWeight, dt);
            UpdateBlink();

            float blink = (float)FacialExpressionMapper.BlinkWeight(
                _faceBlinkStart < 0f ? -1.0 : _faceClock - _faceBlinkStart);
            float mouth = (float)FacialExpressionMapper.MouthWeight(
                _faceClock - _faceSpeakStart, _faceSpeakUntil - _faceSpeakStart);

            if (_rawFace != null) ApplyRawFace(blink, mouth);
            else if (_vrm10Face != null) ApplyVrm10Face(blink, mouth);
            else ApplyVrm0Face(blink, mouth);
        }

        /// <summary>
        /// Named-morph fallback for avatars without declared expressions. Channels are the same
        /// ones the VRM path drives, so the face behaves identically: blink, speaking mouth,
        /// and the emote that is currently fading in or out.
        /// </summary>
        private void ApplyRawFace(float blink, float mouth)
        {
            _rawFace.BeginFrame();
            _rawFace.Set("blink", blink);
            _rawFace.Set("a", mouth * 0.85f);
            _rawFace.Set("o", mouth * 0.25f);
            if (_faceActive != null && _faceWeight > 0.0001f)
                _rawFace.Set(_faceActive, _faceWeight);
            if (_faceFading != null && _faceFadingWeight > 0.0001f)
                _rawFace.Set(_faceFading, _faceFadingWeight);
            _rawFace.EndFrame();
        }

        private void BlendFace(string target, float targetWeight, float dt)
        {
            if (!string.Equals(target, _faceActive, StringComparison.Ordinal))
            {
                _faceFading = _faceActive;
                _faceFadingWeight = _faceWeight;
                _faceActive = target;
                _faceWeight = 0f;
            }

            // A snapped frame has no time to blend; apply the target at once.
            float step = dt <= 0f ? 1f : dt / (float)FacialExpressionMapper.BlendSeconds;
            _faceWeight = _faceActive == null ? 0f : Mathf.MoveTowards(_faceWeight, targetWeight, step);

            if (_faceFading != null)
            {
                _faceFadingWeight = Mathf.MoveTowards(_faceFadingWeight, 0f, step);
                if (_faceFadingWeight <= 0.0001f)
                {
                    _faceFading = null;
                    _faceFadingWeight = 0f;
                }
            }
        }

        private void UpdateBlink()
        {
            if (_faceBlinkStart < 0f)
            {
                if (_faceClock >= _faceNextBlinkAt) _faceBlinkStart = _faceClock;
                return;
            }
            if (_faceClock - _faceBlinkStart >= (float)FacialExpressionMapper.BlinkTotalSeconds)
            {
                _faceBlinkStart = -1f;
                _faceBlinkIndex++;
                _faceNextBlinkAt = _faceClock + (float)FacialExpressionMapper.BlinkInterval(_faceBlinkIndex);
            }
        }

        /// <summary>
        /// VRM 0.x: one call sets every driven channel; the merger keeps channels we never touch.
        /// The list and the structs are reused, so a frame allocates nothing.
        /// </summary>
        private void ApplyVrm0Face(float blink, float mouth)
        {
            _vrm0FaceValues.Clear();
            _vrm0FaceValues.Add(new KeyValuePair<BlendShapeKey, float>(
                BlendShapeKey.CreateFromPreset(BlendShapePreset.Blink), blink));
            if (_faceActive != null && _faceWeight > 0.0001f)
                _vrm0FaceValues.Add(new KeyValuePair<BlendShapeKey, float>(Vrm0Key(_faceActive), _faceWeight));
            if (_faceFading != null && _faceFadingWeight > 0.0001f)
                _vrm0FaceValues.Add(new KeyValuePair<BlendShapeKey, float>(Vrm0Key(_faceFading), _faceFadingWeight));
            if (mouth > 0.0001f)
            {
                // 0.x names mouth shapes by vowel: A reads as an open jaw, O rounds the lips.
                _vrm0FaceValues.Add(new KeyValuePair<BlendShapeKey, float>(
                    BlendShapeKey.CreateFromPreset(BlendShapePreset.A), mouth * 0.85f));
                _vrm0FaceValues.Add(new KeyValuePair<BlendShapeKey, float>(
                    BlendShapeKey.CreateFromPreset(BlendShapePreset.O), mouth * 0.25f));
            }
            _vrm0Face.SetValues(_vrm0FaceValues);
            _vrm0Face.Apply();
        }

        /// <summary>
        /// VRM 1.0: the expression controller ignores keys the model does not define, so unknown
        /// custom names are safe. Blink and mouth are written every frame to avoid stale weights.
        /// </summary>
        private void ApplyVrm10Face(float blink, float mouth)
        {
            if (_vrm10Face.Runtime == null) return;
            Vrm10RuntimeExpression expression = _vrm10Face.Runtime.Expression;
            if (expression == null) return;

            expression.SetWeight(ExpressionKey.Blink, blink);
            expression.SetWeight(ExpressionKey.Aa, mouth * 0.85f);
            expression.SetWeight(ExpressionKey.Oh, mouth * 0.25f);
            if (_faceActive != null && _faceWeight > 0.0001f)
                expression.SetWeight(Vrm10Key(_faceActive), _faceWeight);
            if (_faceFading != null && _faceFadingWeight > 0.0001f)
                expression.SetWeight(Vrm10Key(_faceFading), _faceFadingWeight);
        }

        /// <summary>Canonical preset name to the VRM 0.x blend-shape key. Surprised has no 0.x preset,
        /// so it resolves through the model's custom channels (case-insensitive).</summary>
        private BlendShapeKey Vrm0Key(string name)
        {
            switch (name)
            {
                case FacialExpressions.Happy: return BlendShapeKey.CreateFromPreset(BlendShapePreset.Joy);
                case FacialExpressions.Angry: return BlendShapeKey.CreateFromPreset(BlendShapePreset.Angry);
                case FacialExpressions.Sad: return BlendShapeKey.CreateFromPreset(BlendShapePreset.Sorrow);
                case FacialExpressions.Relaxed: return BlendShapeKey.CreateFromPreset(BlendShapePreset.Fun);
                case FacialExpressions.Neutral: return BlendShapeKey.CreateFromPreset(BlendShapePreset.Neutral);
                default:
                    return _vrm0CustomKeys.TryGetValue(name, out BlendShapeKey key)
                        ? key
                        : BlendShapeKey.CreateUnknown(name);
            }
        }

        /// <summary>Canonical preset name to the VRM 1.0 expression key.</summary>
        private ExpressionKey Vrm10Key(string name)
        {
            switch (name)
            {
                case FacialExpressions.Happy: return ExpressionKey.Happy;
                case FacialExpressions.Angry: return ExpressionKey.Angry;
                case FacialExpressions.Sad: return ExpressionKey.Sad;
                case FacialExpressions.Relaxed: return ExpressionKey.Relaxed;
                case FacialExpressions.Surprised: return ExpressionKey.Surprised;
                case FacialExpressions.Neutral: return ExpressionKey.Neutral;
                default:
                    return _vrm10CustomKeys.TryGetValue(name, out ExpressionKey key)
                        ? key
                        : ExpressionKey.CreateCustom(name);
            }
        }

        /// <summary>
        /// Rotates the head (and part of the neck) toward a world target, clamped so the avatar
        /// cannot twist its neck past a natural angle. The turn axis is the head's own crown
        /// direction: vertical while standing and sitting, along the body when lying in bed.
        /// </summary>
        private PerformanceDef ResolvePerformance(ActiveSegment current, SelfState self)
        {
            if (_performances == null || current == null || current.Segment == null) return null;
            Segment segment = current.Segment;
            if (string.Equals(segment.Kind, SegKinds.Travel, StringComparison.Ordinal) ||
                string.Equals(segment.Kind, SegKinds.ApproachHold, StringComparison.Ordinal))
                return null;
            return _performances.Select(segment.Verb, segment.ObjectId, self.AnchorKey);
        }

        /// <summary>
        /// Samples a legacy clip over the avatar and keeps the room's own adaptation on top: the
        /// posture frame, seated leg IK and head look. Blend-in is a short pose-space cross-fade so
        /// entering or leaving a clip never snaps. One-shot clips clamp on their last frame; loop
        /// clips author seamless motion. The sample origin accounts for entering mid-segment.
        /// </summary>
        private void PlayClip(AnimationClip clip, bool loop, ActiveSegment current, WorldSnapshot snapshot,
            string posture, float deltaTime)
        {
            long startTicks = current == null ? 0L : current.Start.Ticks;
            bool entering = !_clipActive || !ReferenceEquals(_activeClip, clip) || _clipStartTicks != startTicks;
            if (entering)
            {
                CapturePose(_blendFrom);
                _clipActive = true;
                _activeClip = clip;
                _clipLoop = loop;
                _clipStartTicks = startTicks;
                _clipPosture = posture;
                _clipTime = InitialClipTime(clip, loop, current, snapshot);
                _clipBlend = 0f;
                _walking = false;
                _posture = posture;
                ApplyAvatarPosture();
            }
            else if (!string.Equals(posture, _clipPosture, StringComparison.Ordinal))
            {
                // The segment kept the same clip but the body changed pose (for example after a
                // posture change); rebase on the new procedural pose and fade again.
                CapturePose(_blendFrom);
                _clipPosture = posture;
                _clipBlend = 0f;
                _posture = posture;
                ApplyAvatarPosture();
            }

            _clipTime += Mathf.Max(0f, deltaTime);
            float duration = clip.length;
            float sampleTime = 0f;
            if (duration > 0.0001f)
                sampleTime = _clipLoop ? Mathf.Repeat(_clipTime, duration) : Mathf.Min(_clipTime, duration - 0.0001f);
            clip.SampleAnimation(_avatar.gameObject, Mathf.Max(0f, sampleTime));

            _clipBlend = Mathf.Min(1f, _clipBlend + Mathf.Max(0f, deltaTime) / ClipBlendSeconds);
            if (_clipBlend < 1f && _blendFrom.Count > 0)
            {
                CapturePose(_blendTo);
                BlendPose(_blendFrom, _blendTo, Mathf.SmoothStep(0f, 1f, _clipBlend));
            }

            // A clip may carry a root track or settle the hips differently; the room's posture
            // frame stays authoritative so seated/lying characters remain on their furniture.
            ApplyAvatarFrame(posture);
            if (string.Equals(posture, "sitting", StringComparison.OrdinalIgnoreCase)) PoseSeatedLegs();
        }

        private static float InitialClipTime(AnimationClip clip, bool loop, ActiveSegment current,
            WorldSnapshot snapshot)
        {
            if (clip == null || clip.length <= 0.0001f) return 0f;
            double elapsed = 0.0;
            if (current != null && snapshot != null)
                elapsed = (snapshot.Cursor - current.Start).TotalSeconds;
            if (elapsed < 0.0) elapsed = 0.0;
            return loop
                ? (float)(elapsed % clip.length)
                : (float)Math.Min(elapsed, clip.length);
        }

        private void EndClip()
        {
            if (!_clipActive) return;
            _clipActive = false;
            _activeClip = null;
            _clipBlend = 1f;
            _blendFrom.Clear();
            _blendTo.Clear();
            if (_hasAvatar) ApplyAvatarPosture();
        }

        private void CapturePose(List<BonePose> pose)
        {
            pose.Clear();
            if (_avatar == null) return;
            foreach (Transform transform in _avatar.GetComponentsInChildren<Transform>(true))
            {
                if (transform == _avatar) continue; // the posture frame owns the instance root
                pose.Add(new BonePose
                {
                    Transform = transform,
                    Rotation = transform.localRotation,
                    Position = transform.localPosition
                });
            }
        }

        private static void BlendPose(List<BonePose> from, List<BonePose> to, float weight)
        {
            int count = Mathf.Min(from.Count, to.Count);
            for (int i = 0; i < count; i++)
            {
                BonePose source = from[i];
                BonePose target = to[i];
                if (source.Transform == null || !ReferenceEquals(source.Transform, target.Transform)) continue;
                source.Transform.localRotation = Quaternion.Slerp(source.Rotation, target.Rotation, weight);
                source.Transform.localPosition = Vector3.Lerp(source.Position, target.Position, weight);
            }
        }

        private void UpdateHeadLook(Vector3 target, bool hasTarget, bool fromRest, float deltaTime)
        {
            if (!_hasAvatar || _animator == null) return;
            Transform head = _animator.GetBoneTransform(HumanBodyBones.Head);
            if (head == null) return;
            Transform neck = _animator.GetBoneTransform(HumanBodyBones.Neck);

            if (fromRest)
            {
                if (neck != null && _restPose.TryGetValue(neck, out Quaternion neckRest))
                    neck.localRotation = neckRest;
                if (_restPose.TryGetValue(head, out Quaternion headRest))
                    head.localRotation = headRest;
            }

            // Turn around the head's own crown axis instead of world up. Standing and sitting are
            // the same as before, but a lying avatar can still turn its face toward the room.
            Vector3 axis = head.up;
            if (axis.sqrMagnitude < 1e-6f) axis = _avatar != null ? _avatar.up : Vector3.up;
            if (axis.sqrMagnitude < 1e-6f) return;
            axis.Normalize();

            float targetTurn = 0f;
            if (hasTarget)
            {
                Vector3 facing = Vector3.ProjectOnPlane(head.TransformDirection(Vector3.forward), axis);
                Vector3 direction = Vector3.ProjectOnPlane(target - head.position, axis);
                if (facing.sqrMagnitude >= 1e-6f && direction.sqrMagnitude >= 1e-4f)
                    targetTurn = Mathf.Clamp(Vector3.SignedAngle(facing, direction, axis), -60f, 60f);
            }

            // A head that snaps to a new point turns like a turret. Ease the gaze over a moment
            // of real time, and keep a sub-degree drift underneath it so a held gaze is never
            // frozen. Offsets are relative to the rest pose, so nothing accumulates.
            _headTurn = Mathf.MoveTowards(_headTurn, targetTurn, 200f * Mathf.Max(0f, deltaTime));
            float drift = Mathf.Sin(_faceClock / 7.3f) * 0.7f +
                          Mathf.Sin(_faceClock / 4.1f + 1.7f) * 0.35f;
            float turn = _headTurn + drift;
            if (Mathf.Abs(turn) >= 1e-3f)
            {
                if (neck != null)
                    neck.rotation = Quaternion.AngleAxis(turn * 0.35f, axis) * neck.rotation;
                head.rotation = Quaternion.AngleAxis(turn * 0.65f, axis) * head.rotation;
            }

            UpdateEyeLook(head, target, hasTarget, deltaTime);
        }

        /// <summary>
        /// Aims the eye bones at the gaze target. The head covers the large turns; the eyes take
        /// the last thirty degrees and carry a constant stream of micro-saccades, because a head
        /// that turns while the eyes stay locked to the skull reads as a mannequin. Eye bones are
        /// reset by the posture rebuild (and re-sampled by clips), so the rotation written here is
        /// a delta from rest, never an accumulating offset.
        /// </summary>
        private void UpdateEyeLook(Transform head, Vector3 target, bool hasTarget, float deltaTime)
        {
            if (head == null) return;
            Transform left = _animator.GetBoneTransform(HumanBodyBones.LeftEye);
            Transform right = _animator.GetBoneTransform(HumanBodyBones.RightEye);
            if (left == null && right == null) return;

            float targetYaw = 0f;
            float targetPitch = 0f;
            if (hasTarget)
            {
                Vector3 to = target - head.position;
                if (to.sqrMagnitude > 1e-6f)
                {
                    to.Normalize();
                    targetYaw = Mathf.Clamp(
                        Mathf.Atan2(Vector3.Dot(to, head.right), Vector3.Dot(to, head.forward)) * Mathf.Rad2Deg,
                        -30f, 30f);
                    targetPitch = Mathf.Clamp(
                        Mathf.Asin(Mathf.Clamp(Vector3.Dot(to, head.up), -1f, 1f)) * Mathf.Rad2Deg,
                        -16f, 16f);
                }
            }

            _eyeYaw = Mathf.MoveTowardsAngle(_eyeYaw, targetYaw, 260f * Mathf.Max(0f, deltaTime));
            _eyePitch = Mathf.MoveTowardsAngle(_eyePitch, targetPitch, 220f * Mathf.Max(0f, deltaTime));

            // Two incommensurate sines: the pattern does not repeat over a minute, so a held
            // gaze scans and settles the way a living eye does instead of locking like glass.
            float saccadeYaw = Mathf.Sin(_faceClock * 2.30f) * 0.8f +
                               Mathf.Sin(_faceClock * 0.91f + 1.3f) * 0.5f;
            float saccadePitch = Mathf.Sin(_faceClock * 1.77f + 0.4f) * 0.45f;

            // Positive X rotation looks down on a +Z-forward bone, so the pitch is negated.
            Quaternion look = Quaternion.AngleAxis(_eyeYaw + saccadeYaw, head.up) *
                              Quaternion.AngleAxis(-(_eyePitch + saccadePitch), head.right);
            if (left != null) left.rotation = look * left.rotation;
            if (right != null) right.rotation = look * right.rotation;
        }

        private void SetPosture(string posture)
        {
            _posture = posture ?? "standing";
            if (_hasAvatar) ApplyAvatarPosture();
            else ApplyPosture(_posture, 1f);
        }

        /// <summary>
        /// How far the seat furniture extends sideways from its anchor. Hair folded across the
        /// cushion has to stop at the furniture edge, or a tail on a narrow chair lies flat in
        /// the air beside it. Scene meshes are render-only, so the instance's world bounds
        /// projected on the character's right axis stand in for the seat width.
        /// </summary>
        private static float SeatHalfWidth(ObjectDef seatObject, SceneBuildResult scene, Vector3 right)
        {
            const float fallback = 0.62f;
            if (seatObject == null || scene == null) return fallback;
            string node = !string.IsNullOrEmpty(seatObject.Node) ? seatObject.Node : seatObject.Id;
            if (string.IsNullOrEmpty(node) ||
                !scene.Instances.TryGetValue(node, out Transform instance) || instance == null)
                return fallback;

            Bounds bounds = default(Bounds);
            bool has = false;
            foreach (Renderer renderer in instance.GetComponentsInChildren<Renderer>())
            {
                if (renderer == null) continue;
                if (!has)
                {
                    bounds = renderer.bounds;
                    has = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }
            if (!has) return fallback;

            Vector3 extents = bounds.extents;
            float halfWidth = Mathf.Abs(right.x) * extents.x + Mathf.Abs(right.z) * extents.z;
            return Mathf.Clamp(halfWidth, 0.28f, 1.2f);
        }

        private void ResolvePose(SelfState self, RoomDefinition room, SceneBuildResult scene,
            RoomCameraRig cameras, out Vector3 position, out float yaw,
            out Vector3 gazeTarget, out bool hasGaze)
        {
            position = new Vector3(2f, 0f, 2f);
            yaw = 0f;
            gazeTarget = Vector3.zero;
            hasGaze = false;

            ObjectDef anchorObject = null;
            AnchorDef anchor = null;
            ResolveAnchor(self.AnchorKey, room, out anchorObject, out anchor);
            if (anchor == null && room != null && room.Start != null)
                ResolveAnchor(room.Start.Anchor, room, out anchorObject, out anchor);

            if (self.Pos != null && self.Pos.Length >= 2)
            {
                position = new Vector3(self.Pos[0], 0f, self.Pos[1]);
                if (anchor != null && anchor.Pos != null && anchor.Pos.Length >= 3 &&
                    !string.Equals(self.Posture, "standing", StringComparison.Ordinal))
                    position.y = anchor.Pos[1];
            }
            else if (anchor != null && anchor.Pos != null && anchor.Pos.Length >= 3)
            {
                position = new Vector3(anchor.Pos[0], anchor.Pos[1], anchor.Pos[2]);
            }
            else if (!string.IsNullOrEmpty(self.Zone) && TryZoneFloorPoint(self.Zone, room, out Vector3 zonePoint))
            {
                // go_to a zone has no coordinates in the core model; use the average anchor of
                // the objects that live in that zone so the body stands somewhere sensible
                // instead of falling back to the room start.
                position = zonePoint;
            }

            // Standing at an object whose only anchor is a seat must not put the feet on the
            // cushion: step out toward the open room.
            if (anchor != null && IsSeatPose(anchor.Pose) && !IsSeatPose(self.Posture) &&
                TryStandPoint(position, room, out Vector3 standPoint))
                position = standPoint;

            bool hasAnchorFacing = anchor != null && anchor.Facing != null;
            if (hasAnchorFacing)
                yaw = ResolveYaw(anchor.Facing, room, scene, position, yaw);

            if (!string.IsNullOrEmpty(self.Gaze))
            {
                Vector3 pivot;
                if (string.Equals(self.Gaze, "observer", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(self.Gaze, "camera", StringComparison.OrdinalIgnoreCase))
                {
                    Camera active = cameras == null ? null : cameras.Active;
                    if (active != null)
                    {
                        gazeTarget = active.transform.position;
                        hasGaze = true;
                    }
                }
                else if (scene != null && scene.Pivots.TryGetValue(self.Gaze, out pivot))
                {
                    gazeTarget = pivot;
                    hasGaze = true;
                }
            }

            // Only fall back to a full body turn when the anchor has no facing of its own.
            if (hasGaze && !hasAnchorFacing)
                yaw = YawTo(position, gazeTarget);
        }

        /// <summary>
        /// Resolves a travel segment's destination without touching Core state. Prefers the
        /// anchor's authored position, then floor coordinates, then the zone's object anchors.
        /// The yaw is NaN when the destination has no authored facing; the caller then faces
        /// along the walk direction.
        /// </summary>
        private static bool ResolveTravelDestination(Segment seg, RoomDefinition room, SceneBuildResult scene,
            out Vector3 position, out float yaw, out string anchorPose)
        {
            position = Vector3.zero;
            yaw = float.NaN;
            anchorPose = null;
            if (seg == null) return false;

            ObjectDef owner;
            AnchorDef anchor;
            ResolveAnchor(seg.ToAnchorKey, room, out owner, out anchor);
            if (anchor != null && anchor.Pos != null && anchor.Pos.Length >= 3)
                position = new Vector3(anchor.Pos[0], anchor.Pos[1], anchor.Pos[2]);
            else if (seg.ToPos != null && seg.ToPos.Length >= 2)
                position = new Vector3(seg.ToPos[0], 0f, seg.ToPos[1]);
            else if (!TryZoneFloorPoint(seg.ToZone, room, out position))
                return false;

            if (anchor != null)
            {
                anchorPose = anchor.Pose;
                if (anchor.Facing != null)
                    yaw = ResolveYaw(anchor.Facing, room, scene, position, yaw);
            }
            return true;
        }

        private static bool IsSeatPose(string posture)
        {
            // Room anchors spell the pose as "sit"; Core posts the running posture as "sitting".
            return string.Equals(posture, "sit", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(posture, "sitting", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(posture, "lie", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(posture, "lying", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(posture, "lean", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(posture, "leaning", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Where a standing body waits when the target object only has a seat anchor. The room
        /// has no navigation mesh here, so "open" means the direction from the seat toward the
        /// average anchor of everything in the room, which is always away from the wall a sofa
        /// or desk is pushed against.
        /// </summary>
        private static bool TryStandPoint(Vector3 anchor, RoomDefinition room, out Vector3 point)
        {
            point = anchor;
            Vector3 center = Vector3.zero;
            int count = 0;
            if (room != null && room.Objects != null)
            {
                foreach (ObjectDef obj in room.Objects)
                {
                    if (obj == null || obj.Anchors == null) continue;
                    foreach (AnchorDef item in obj.Anchors)
                    {
                        if (item == null || item.Pos == null || item.Pos.Length < 3) continue;
                        center += new Vector3(item.Pos[0], 0f, item.Pos[2]);
                        count++;
                    }
                }
            }
            Vector3 direction = count > 0 ? center / count - anchor : Vector3.zero;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.0001f) return false;
            direction.Normalize();
            point = anchor + direction * StandApproachSide;
            point.y = 0f;
            return true;
        }

        /// <summary>
        /// Where a standing body should wait before taking a seated or lying pose. The anchor is
        /// the body's final position (mattress centre, seat centre), so the walk stops to one
        /// side of it; the side perpendicular to the bed/chair's authored facing is chosen, and
        /// the side nearer the approach direction wins. Standing poses have no approach offset.
        /// </summary>
        private static bool TryApproachPoint(Vector3 anchor, float yaw, string posture, Vector3 from,
            out Vector3 point)
        {
            point = anchor;
            float distance;
            if (string.Equals(posture, "lying", StringComparison.OrdinalIgnoreCase)) distance = LieApproachSide;
            else if (string.Equals(posture, "sitting", StringComparison.OrdinalIgnoreCase)) distance = SitApproachSide;
            else if (string.Equals(posture, "leaning", StringComparison.OrdinalIgnoreCase)) distance = LeanApproachSide;
            else return false;

            Vector3 side;
            if (!float.IsNaN(yaw))
            {
                float radians = yaw * Mathf.Deg2Rad;
                // Forward is (sin yaw, 0, cos yaw); the side is its perpendicular.
                side = new Vector3(Mathf.Cos(radians), 0f, -Mathf.Sin(radians));
            }
            else
            {
                side = from - anchor;
                side.y = 0f;
                if (side.sqrMagnitude < 0.0001f) return false;
                side.Normalize();
            }

            Vector3 towardFrom = from - anchor;
            towardFrom.y = 0f;
            if (Vector3.Dot(side, towardFrom) < 0f) side = -side;

            point = anchor + side * distance;
            point.y = 0f;
            return true;
        }

        /// <summary>
        /// Average floor position of every anchor belonging to objects in the zone. Zones are a
        /// logical grouping and carry no transform in the room model, so this is the presentation
        /// layer's best engine-independent stand-in for "somewhere in that area".
        /// </summary>
        private static bool TryZoneFloorPoint(string zoneId, RoomDefinition room, out Vector3 point)
        {
            point = Vector3.zero;
            if (string.IsNullOrEmpty(zoneId) || room == null || room.Objects == null) return false;

            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (ObjectDef candidate in room.Objects)
            {
                if (candidate == null || candidate.Anchors == null ||
                    !string.Equals(candidate.Zone, zoneId, StringComparison.Ordinal)) continue;
                foreach (AnchorDef anchor in candidate.Anchors)
                {
                    if (anchor == null || anchor.Pos == null || anchor.Pos.Length < 3) continue;
                    sum += new Vector3(anchor.Pos[0], 0f, anchor.Pos[2]);
                    count++;
                }
            }
            if (count == 0) return false;
            point = sum / count;
            point.y = 0f;
            return true;
        }

        private static void ResolveAnchor(string key, RoomDefinition room, out ObjectDef owner, out AnchorDef anchor)
        {
            owner = null;
            anchor = null;
            if (string.IsNullOrEmpty(key) || room == null || room.Objects == null) return;
            int slash = key.IndexOf('/');
            if (slash <= 0) return;
            string objectId = key.Substring(0, slash);
            string anchorId = key.Substring(slash + 1);
            foreach (var candidate in room.Objects)
            {
                if (candidate == null || !string.Equals(candidate.Id, objectId, StringComparison.Ordinal)) continue;
                owner = candidate;
                if (candidate.Anchors == null) return;
                foreach (var candidateAnchor in candidate.Anchors)
                    if (candidateAnchor != null && string.Equals(candidateAnchor.Id, anchorId, StringComparison.Ordinal))
                    {
                        anchor = candidateAnchor;
                        return;
                    }
                return;
            }
        }

        private static float ResolveYaw(FacingDef facing, RoomDefinition room, SceneBuildResult scene,
            Vector3 position, float fallback)
        {
            if (facing.Yaw.HasValue) return (float)facing.Yaw.Value;
            if (!string.IsNullOrEmpty(facing.Object) && scene != null)
            {
                Vector3 pivot;
                if (scene.Pivots.TryGetValue(facing.Object, out pivot))
                    return YawTo(position, pivot);
            }
            return fallback;
        }

        private static float YawTo(Vector3 from, Vector3 to)
        {
            Vector3 direction = to - from;
            direction.y = 0f;
            if (direction.sqrMagnitude < 0.0001f) return 0f;
            return Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
        }

        private void CaptureRestPose()
        {
            _restPose.Clear();
            foreach (HumanBodyBones bone in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (bone == HumanBodyBones.LastBone) continue;
                Transform transform = _animator.GetBoneTransform(bone);
                if (transform != null && !_restPose.ContainsKey(transform))
                    _restPose[transform] = transform.localRotation;
            }
        }

        /// <summary>
        /// VRM avatars keep the materials they were authored with: MToon materials arrive on
        /// AIRoom/MToonURP through AirRoomVrmMaterialGenerator, and other materials stay on
        /// UniVRM's URP unlit/pbr importers. Nothing here rewrites colours, textures or outlines;
        /// the room's lighting and post-processing supply the scene mood without flattening the
        /// author's own look.
        /// </summary>
        private void ReportAvatarMaterials(RuntimeGltfInstance instance)
        {
            var seen = new HashSet<Material>();
            var surfaces = new HashSet<string>();
            int mtoon = 0;
            int outlineOff = 0;
            int unlit = 0;
            int urp = 0;
            int other = 0;
            foreach (Material material in instance.Materials)
            {
                if (material == null || !seen.Add(material) || material.shader == null) continue;
                string shader = material.shader.name;
                if (string.Equals(shader, AirRoomVrmMaterialGenerator.MToonShaderName, StringComparison.Ordinal))
                {
                    mtoon++;
                    // One line per distinct texture + tint: VRM material names ("0".."17") say
                    // nothing, and the base atlas is what the character grade keys off. These
                    // values make a misclassification visible in the player log instead of
                    // only in the render.
                    Texture main = material.GetTexture("_MainTex");
                    string surface = (main != null ? main.name : "?") + "|" +
                                     material.GetColor("_Color").maxColorComponent.ToString("0.00");
                    if (surfaces.Add(surface))
                    {
                        Color tint = material.GetColor("_Color");
                        Color shade = material.GetColor("_ShadeColor");
                        Debug.Log("[AIRoom] avatar surface " + (main != null ? main.name : "?") +
                                  " tint=(" + tint.r.ToString("0.00") + "," + tint.g.ToString("0.00") +
                                  "," + tint.b.ToString("0.00") + ") shade=(" + shade.r.ToString("0.00") +
                                  "," + shade.g.ToString("0.00") + "," + shade.b.ToString("0.00") +
                                  ") toony=" + material.GetFloat("_ShadeToony").ToString("0.00") +
                                  " shift=" + material.GetFloat("_ShadeShift").ToString("0.00") +
                                  " outline=" + material.GetFloat("_OutlineWidthMode").ToString("0"));
                    }
                    // MToon always has an outline pass, but it draws nothing when the author chose
                    // "None". Disabling it removes one draw call per submesh without changing the look.
                    if (material.GetFloat("_OutlineWidthMode") < 0.5f &&
                        material.GetShaderPassEnabled("MToonOutline"))
                    {
                        material.SetShaderPassEnabled("MToonOutline", false);
                        outlineOff++;
                    }
                }
                else if (string.Equals(shader, "UniGLTF/UniUnlit", StringComparison.Ordinal) ||
                         shader.StartsWith("Unlit/", StringComparison.Ordinal))
                    unlit++;
                else if (shader.StartsWith("Universal Render Pipeline/", StringComparison.Ordinal))
                    urp++;
                else
                    other++;
            }

            Debug.Log("[AIRoom] avatar materials: MToon=" + mtoon + " outline-off=" + outlineOff +
                      " unlit=" + unlit + " urp=" + urp + " other=" + other);
            if (mtoon == 0)
                Debug.LogWarning("[AIRoom] avatar has no MToon material; its authored toon shading is not reproduced.");
        }

        private void ResetAvatarPose()
        {
            foreach (var pair in _restPose)
                if (pair.Key != null) pair.Key.localRotation = pair.Value;
        }

        /// <summary>
        /// Rotates a bone so the line from it to a child points along a direction expressed in
        /// character-root space. This avoids depending on each rig's bone axes or rest rotations.
        /// </summary>
        private void Aim(HumanBodyBones bone, HumanBodyBones childBone, Vector3 localDirection)
        {
            Transform transform = _animator.GetBoneTransform(bone);
            Transform child = _animator.GetBoneTransform(childBone);
            if (transform == null || child == null) return;
            Vector3 current = child.position - transform.position;
            if (current.sqrMagnitude < 0.000001f) return;
            Vector3 desired = _root.TransformDirection(localDirection.normalized);
            transform.rotation = Quaternion.FromToRotation(current, desired) * transform.rotation;
        }

        /// <summary>
        /// Analytic two-bone IK (upper/lower limb). The tip is placed on a world-space target and
        /// the middle joint bends toward a hint point, so elbows and knees cannot flip or twist the
        /// shoulder. Targets outside the limb's reach are clamped instead of stretching the chain.
        /// This is the minimum motion-constraint layer for procedural poses: joints stay within
        /// their natural bend plane and the solver never produces a reversed elbow or knee.
        /// </summary>
        private bool SolveTwoBone(HumanBodyBones rootBone, HumanBodyBones midBone, HumanBodyBones tipBone,
            Vector3 targetWorld, Vector3 hintWorld)
        {
            Transform root = _animator.GetBoneTransform(rootBone);
            Transform mid = _animator.GetBoneTransform(midBone);
            Transform tip = _animator.GetBoneTransform(tipBone);
            if (root == null || mid == null || tip == null) return false;

            Vector3 origin = root.position;
            float upperLength = Vector3.Distance(origin, mid.position);
            float lowerLength = Vector3.Distance(mid.position, tip.position);
            if (upperLength < 1e-5f || lowerLength < 1e-5f) return false;

            Vector3 toTarget = targetWorld - origin;
            float distance = toTarget.magnitude;
            if (distance < 1e-5f) return false;
            distance = Mathf.Clamp(distance, Mathf.Abs(upperLength - lowerLength) + 1e-4f,
                upperLength + lowerLength - 1e-4f);

            Vector3 forward = toTarget.normalized;
            Vector3 bend = hintWorld - origin;
            bend -= forward * Vector3.Dot(bend, forward);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.Cross(forward, Vector3.up);
            if (bend.sqrMagnitude < 1e-6f) bend = Vector3.Cross(forward, Vector3.right);
            bend.Normalize();

            // Law of cosines for the angle between the target line and the upper bone.
            float cosUpper = Mathf.Clamp((upperLength * upperLength + distance * distance -
                                          lowerLength * lowerLength) / (2f * upperLength * distance), -1f, 1f);
            float sinUpper = Mathf.Sqrt(Mathf.Max(0f, 1f - cosUpper * cosUpper));
            Vector3 upperDirection = (forward * cosUpper + bend * sinUpper).normalized;
            Vector3 midPosition = origin + upperDirection * upperLength;
            Vector3 lowerDirection = (targetWorld - midPosition).normalized;

            AimWorld(root, mid, upperDirection);
            AimWorld(mid, tip, lowerDirection);
            return true;
        }

        private static void AimWorld(Transform bone, Transform child, Vector3 worldDirection)
        {
            Vector3 current = child.position - bone.position;
            if (current.sqrMagnitude < 1e-8f) return;
            bone.rotation = Quaternion.FromToRotation(current, worldDirection) * bone.rotation;
        }

        private static Quaternion FacingRotation()
        {
            // UniVRM imports this VRM 0.x model facing +Z (the same forward Unity uses), so no
            // extra half turn: the character's forward is the room's +Z yaw direction. The old
            // 180-degree correction turned the body away from the desk and made every pose look
            // like the head and torso were reversed.
            return Quaternion.identity;
        }

        private void ApplyAvatarPosture()
        {
            if (!_hasAvatar || _avatar == null) return;

            bool sitting = string.Equals(_posture, "sitting", StringComparison.OrdinalIgnoreCase);
            bool lying = string.Equals(_posture, "lying", StringComparison.OrdinalIgnoreCase);
            ApplyAvatarFrame(_posture);

            ResetAvatarPose();
            if (sitting) PoseSeated();
            else if (lying) PoseLying();
            else PoseStanding();

            // Pose verification aid: world-space bone landmarks make it possible to check a
            // procedural pose against the room geometry without eyeballing a screenshot.
            LogLandmarks(lying);
        }

        /// <summary>
        /// Places the avatar instance for a posture. Kept separate from the bone pose so clip
        /// playback can reassert the frame after sampling without resetting the sampled bones.
        /// </summary>
        private void ApplyAvatarFrame(string posture)
        {
            if (_avatar == null) return;

            _avatar.localPosition = Vector3.zero;
            _avatar.localRotation = FacingRotation();
            if (string.Equals(posture, "sitting", StringComparison.OrdinalIgnoreCase))
            {
                _avatar.localPosition = new Vector3(0f, -_hipHeight + SeatPelvisLift, 0f);
            }
            else if (string.Equals(posture, "lying", StringComparison.OrdinalIgnoreCase))
            {
                _avatar.localPosition = new Vector3(0f, LyingBackOffset, 0f);
                _avatar.localRotation = FacingRotation() * Quaternion.Euler(-90f, 0f, 0f);
            }
            else if (string.Equals(posture, "leaning", StringComparison.OrdinalIgnoreCase))
            {
                _avatar.localRotation = FacingRotation() * Quaternion.Euler(6f, 0f, 0f);
            }
        }

        private void LogLandmarks(bool lying)
        {
            if (!lying || _animator == null || _root == null) return;
            Transform head = _animator.GetBoneTransform(HumanBodyBones.Head);
            Transform foot = _animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform hand = _animator.GetBoneTransform(HumanBodyBones.LeftHand);
            Debug.Log("[AIRoom] pose=lying root=" + _root.position.ToString("F3") +
                      " avatarRot=" + _avatar.localRotation.eulerAngles.ToString("F1") +
                      " hips=" + (_hips != null ? _hips.position.ToString("F3") : "-") +
                      " foot=" + (foot != null ? foot.position.ToString("F3") : "-") +
                      " head=" + (head != null ? head.position.ToString("F3") : "-") +
                      " hand=" + (hand != null ? hand.position.ToString("F3") : "-"));
        }

        /// <summary>
        /// Limbs follow the body frame, not gravity: the avatar is rotated onto its back, so
        /// aiming in root space (like the standing pose does) would pull the legs back down.
        /// </summary>
        private void PoseLying()
        {
            // A small negative Z component in avatar space aims the limbs slightly toward the
            // back, i.e. down onto the mattress, so arms and heels settle instead of hovering.
            AimAvatar(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, new Vector3(-0.03f, -1f, -0.02f));
            AimAvatar(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, new Vector3(0.03f, -1f, -0.02f));
            AimAvatar(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, new Vector3(-0.02f, -1f, -0.02f));
            AimAvatar(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, new Vector3(0.02f, -1f, -0.02f));
            AimAvatar(HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, new Vector3(-0.03f, -0.12f, 1f));
            AimAvatar(HumanBodyBones.RightFoot, HumanBodyBones.RightToes, new Vector3(0.03f, -0.12f, 1f));
            AimAvatar(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, new Vector3(-0.08f, -1f, -0.03f));
            AimAvatar(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, new Vector3(0.08f, -1f, -0.03f));
            AimAvatar(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, new Vector3(-0.03f, -1f, -0.02f));
            AimAvatar(HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, new Vector3(0.03f, -1f, -0.02f));
        }

        private void AimAvatar(HumanBodyBones bone, HumanBodyBones childBone, Vector3 localDirection)
        {
            Transform boneTransform = _animator.GetBoneTransform(bone);
            Transform child = _animator.GetBoneTransform(childBone);
            if (boneTransform == null || child == null) return;
            Vector3 desired = _avatar.TransformDirection(localDirection.normalized);
            boneTransform.rotation = Quaternion.FromToRotation(child.position - boneTransform.position, desired)
                * boneTransform.rotation;
        }

        private void PoseStanding()
        {
            Aim(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, new Vector3(-0.03f, -1f, 0.02f));
            Aim(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, new Vector3(0.03f, -1f, 0.02f));
            Aim(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, new Vector3(-0.02f, -1f, 0.02f));
            Aim(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, new Vector3(0.02f, -1f, 0.02f));
            Aim(HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, new Vector3(-0.03f, -0.12f, 1f));
            Aim(HumanBodyBones.RightFoot, HumanBodyBones.RightToes, new Vector3(0.03f, -0.12f, 1f));

            Aim(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, new Vector3(-0.18f, -1f, 0.03f));
            Aim(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, new Vector3(0.18f, -1f, 0.03f));
            Aim(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, new Vector3(-0.05f, -1f, 0.06f));
            Aim(HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, new Vector3(0.05f, -1f, 0.06f));
            RelaxFingers(true);
            RelaxFingers(false);
        }

        /// <summary>
        /// Procedural walk cycle: the standing pose is rebuilt from the rest pose every frame,
        /// then the legs and arms swing in opposition. Rebuilding matters because the Aim helper
        /// rotates from the current bone direction; without a reset the swing would accumulate
        /// and the avatar would slowly corkscrew. The phase is driven by walking speed, so the
        /// feet keep pace with the body instead of sliding.
        /// </summary>
        private void ApplyWalkPose(float phase, float amplitude)
        {
            ResetAvatarPose();
            PoseStanding();

            float a = Mathf.Clamp01(amplitude);
            float swing = Mathf.Sin(phase);
            float stride = swing * 0.40f * a;
            float armSwing = swing * 0.26f * a;
            // The leg travelling forward bends at the knee; the planted one stays long. Without
            // the lift the feet skate and the walk reads as a rigid pendulum.
            float liftLeft = Mathf.Max(0f, Mathf.Cos(phase)) * a;
            float liftRight = Mathf.Max(0f, -Mathf.Cos(phase)) * a;

            // The pelvis leads the step and the ribcage counters it; that opposition is most of
            // what separates a body walking from a model sliding across the floor.
            AddBodyYaw(HumanBodyBones.Hips, -swing * 4.5f * a);

            Aim(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, new Vector3(-0.03f, -1f, stride));
            Aim(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, new Vector3(0.03f, -1f, -stride));
            Aim(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
                new Vector3(-0.02f, -1f, 0.02f + stride * 0.15f - liftLeft * 0.6f));
            Aim(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
                new Vector3(0.02f, -1f, 0.02f - stride * 0.15f - liftRight * 0.6f));
            Aim(HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes,
                new Vector3(-0.03f, -0.12f - liftLeft * 0.3f, 1f));
            Aim(HumanBodyBones.RightFoot, HumanBodyBones.RightToes,
                new Vector3(0.03f, -0.12f - liftRight * 0.3f, 1f));

            // A small forward lean places the weight over the leading foot.
            AddBodyPitch(HumanBodyBones.Spine, 2.5f * a);

            Aim(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, new Vector3(-0.18f, -1f, 0.03f - armSwing));
            Aim(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, new Vector3(0.18f, -1f, 0.03f + armSwing));
            Aim(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, new Vector3(-0.05f, -1f, 0.06f - armSwing * 0.5f));
            Aim(HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand, new Vector3(0.05f, -1f, 0.06f + armSwing * 0.5f));
            AddBodyYaw(HumanBodyBones.Chest, swing * 3.2f * a);

            // The body rises while the legs pass and drops at the widest point of the stride.
            _avatar.localPosition = new Vector3(0f, (Mathf.Abs(Mathf.Cos(phase)) - 0.7f) * 0.02f * a, 0f);
        }

        /// <summary>
        /// Ambient body motion for characters no clip owns. The posture is rebuilt from the rest
        /// pose every frame, then a slow breath and an optional arm sway are added on top; without
        /// the rebuild the additive angles would accumulate and the body would drift.
        /// </summary>
        private void ApplyIdleMotion(float time, string posture)
        {
            if (!_hasAvatar || _animator == null) return;

            bool standing = string.Equals(posture, "standing", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(posture, "leaning", StringComparison.OrdinalIgnoreCase);
            // A finished walk leaves its vertical bob on the model; only a standing body lives
            // at the floor height this layer controls.
            if (standing) _avatar.localPosition = Vector3.zero;

            ResetAvatarPose();
            if (string.Equals(posture, "sitting", StringComparison.OrdinalIgnoreCase)) PoseSeated();
            else if (string.Equals(posture, "lying", StringComparison.OrdinalIgnoreCase)) PoseLying();
            else PoseStanding();

            float breath = Mathf.Sin(time * (Mathf.PI * 2f / BreathPeriod));
            float shift = Mathf.Sin(time * (Mathf.PI * 2f / ShiftPeriod) + 0.7f);
            float drift = Mathf.Sin(time * (Mathf.PI * 2f / SwayPeriod) + 2.1f);

            AddBodyPitch(HumanBodyBones.Spine, breath * 0.55f);
            AddBodyPitch(HumanBodyBones.Chest, breath * 0.35f + drift * 0.25f);

            // Weight moves from one foot to the other over a much slower cycle than breathing;
            // without it a standing body is a tripod even when the chest rises.
            AddBodyRoll(HumanBodyBones.Spine, shift * 0.9f);
            AddBodyRoll(HumanBodyBones.Chest, shift * 0.55f);

            // Seated hands stay on the desk; only standing and leaning bodies sway their arms.
            if (standing)
            {
                AddBodyYaw(HumanBodyBones.Chest, shift * 1.5f);
                AddBodyPitch(HumanBodyBones.LeftUpperArm, drift * 0.9f);
                AddBodyPitch(HumanBodyBones.RightUpperArm, -drift * 0.8f);
                AddBodyPitch(HumanBodyBones.LeftLowerArm, drift * 0.5f);
                AddBodyPitch(HumanBodyBones.RightLowerArm, -drift * 0.45f);
            }
        }

        private void AddBodyPitch(HumanBodyBones bone, float degrees)
        {
            if (Mathf.Abs(degrees) < 1e-4f) return;
            Transform transform = _animator.GetBoneTransform(bone);
            if (transform == null || _avatar == null) return;
            // The avatar's own X axis runs across the shoulders in every posture (lying rotates
            // about X), so pitching around it reads as breathing rather than a sideways twist.
            transform.rotation = Quaternion.AngleAxis(degrees, _avatar.right) * transform.rotation;
        }

        private void AddBodyYaw(HumanBodyBones bone, float degrees)
        {
            if (Mathf.Abs(degrees) < 1e-4f) return;
            Transform transform = _animator.GetBoneTransform(bone);
            if (transform == null || _avatar == null) return;
            transform.rotation = Quaternion.AngleAxis(degrees, _avatar.up) * transform.rotation;
        }

        private void AddBodyRoll(HumanBodyBones bone, float degrees)
        {
            if (Mathf.Abs(degrees) < 1e-4f) return;
            Transform transform = _animator.GetBoneTransform(bone);
            if (transform == null || _avatar == null) return;
            transform.rotation = Quaternion.AngleAxis(degrees, _avatar.forward) * transform.rotation;
        }

        /// <summary>
        /// Seated leg placement, also applied after a body clip is sampled: authored sit clips
        /// rarely match this room's seat height and desk distance, so the room keeps the feet on
        /// the floor and the knees over the shins.
        /// </summary>
        private void PoseSeatedLegs()
        {
            // Thighs forward and slightly apart, shins vertical, feet flat on the floor. IK
            // targets are in character-root space; the knee hint points forward so the knee
            // bends the right way no matter how the rest pose is authored.
            Vector3 kneeHint = new Vector3(0f, 0.2f, 1f);
            SolveTwoBone(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
                _root.TransformPoint(new Vector3(-0.10f, -0.35f, 0.36f)), _root.TransformPoint(kneeHint));
            SolveTwoBone(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot,
                _root.TransformPoint(new Vector3(0.10f, -0.35f, 0.36f)), _root.TransformPoint(kneeHint));
            Aim(HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, new Vector3(-0.04f, -0.15f, 1f));
            Aim(HumanBodyBones.RightFoot, HumanBodyBones.RightToes, new Vector3(0.04f, -0.15f, 1f));
        }

        private void PoseSeated()
        {
            PoseSeatedLegs();

            // Torso: upright with a slight forward lean. The neck/head are handled every frame
            // by UpdateHeadLook, which keeps the head upright and aims the gaze.
            Aim(HumanBodyBones.Spine, HumanBodyBones.Chest,
                new Vector3(0f, 1f, _seatedWork ? 0.06f : -0.02f));

            // Arms: wrists rest on the desktop. The elbow hint points outward/down, which is
            // what stops the upper arm from twisting through the chest.
            Vector3 elbowHintLeft = _root.TransformPoint(new Vector3(-0.95f, -0.35f, 0.05f));
            Vector3 elbowHintRight = _root.TransformPoint(new Vector3(0.95f, -0.35f, 0.05f));
            // The desk top in this room sits at world y 0.63 with the seat anchor at 0.44, so a
            // wrist bone two palm-thicknesses above the surface is y 0.22 in root space. Hands
            // flat, fingers curling slightly onto the surface.
            //
            // Without a work surface the same solve would hold the arms out over the knees,
            // exactly as if a keyboard floated in front of the sofa. A lap is a different
            // target: wrists settle on the thighs behind the knees, which is what a body with
            // nowhere to put its hands actually does.
            Vector3 wristLeft = _seatedWork
                ? new Vector3(-0.14f, 0.22f, 0.30f)
                : new Vector3(-0.13f, -0.10f, 0.21f);
            Vector3 wristRight = _seatedWork
                ? new Vector3(0.14f, 0.22f, 0.30f)
                : new Vector3(0.13f, -0.10f, 0.21f);
            // A hand on a lap drifts a couple of millimetres with the breath; a hand on a desk
            // stays put. Either way the wrists never become stone.
            if (!_seatedWork)
            {
                float fidget = Mathf.Sin(_idleClock * 0.7f) * 0.006f;
                wristLeft.y += fidget;
                wristRight.y -= fidget * 0.7f;
            }
            SolveTwoBone(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
                _root.TransformPoint(wristLeft), elbowHintLeft);
            SolveTwoBone(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
                _root.TransformPoint(wristRight), elbowHintRight);
            Vector3 fingerDirection = _seatedWork
                ? new Vector3(0f, -0.05f, 1f)
                : new Vector3(0f, -0.30f, 1f);
            Aim(HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleProximal,
                fingerDirection + new Vector3(-0.05f, 0f, 0f));
            Aim(HumanBodyBones.RightHand, HumanBodyBones.RightMiddleProximal,
                fingerDirection + new Vector3(0.05f, 0f, 0f));
            RelaxFingers(true);
            RelaxFingers(false);
        }

        /// <summary>
        /// Brings the spread rest-pose fingers together and curls them slightly so a hand resting
        /// on a surface does not look like a splayed starfish. Each hand follows its middle
        /// finger direction and the thumb tucks in alongside the index.
        /// </summary>
        private void RelaxFingers(bool left)
        {
            HumanBodyBones middleProximal = left
                ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal;
            HumanBodyBones middleIntermediate = left
                ? HumanBodyBones.LeftMiddleIntermediate : HumanBodyBones.RightMiddleIntermediate;

            Transform middle = _animator.GetBoneTransform(middleProximal);
            Transform middleTip = _animator.GetBoneTransform(middleIntermediate);
            if (middle == null || middleTip == null) return;
            Vector3 direction = middleTip.position - middle.position;
            if (direction.sqrMagnitude < 1e-8f) return;
            direction.Normalize();

            HumanBodyBones[] proximals = left
                ? new[] { HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftLittleProximal }
                : new[] { HumanBodyBones.RightIndexProximal, HumanBodyBones.RightRingProximal, HumanBodyBones.RightLittleProximal };
            HumanBodyBones[] intermediates = left
                ? new[] { HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftLittleIntermediate }
                : new[] { HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightLittleIntermediate };
            HumanBodyBones[] distals = left
                ? new[] { HumanBodyBones.LeftIndexDistal, HumanBodyBones.LeftRingDistal, HumanBodyBones.LeftLittleDistal }
                : new[] { HumanBodyBones.RightIndexDistal, HumanBodyBones.RightRingDistal, HumanBodyBones.RightLittleDistal };

            Vector3 curl = (direction + Vector3.down * 0.12f).normalized;
            for (int i = 0; i < proximals.Length; i++)
            {
                Transform proximal = _animator.GetBoneTransform(proximals[i]);
                Transform intermediate = _animator.GetBoneTransform(intermediates[i]);
                Transform distal = _animator.GetBoneTransform(distals[i]);
                if (proximal != null && intermediate != null)
                    AimWorld(proximal, intermediate, direction);
                if (intermediate != null && distal != null)
                    AimWorld(intermediate, distal, curl);
            }

            // The rest pose splays the thumb up and away from the palm. Lay it alongside the
            // index finger so a resting hand reads as relaxed instead of an open palm.
            Transform thumbProximal = _animator.GetBoneTransform(left
                ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal);
            Transform thumbIntermediate = _animator.GetBoneTransform(left
                ? HumanBodyBones.LeftThumbIntermediate : HumanBodyBones.RightThumbIntermediate);
            Transform thumbDistal = _animator.GetBoneTransform(left
                ? HumanBodyBones.LeftThumbDistal : HumanBodyBones.RightThumbDistal);
            Vector3 thumbDirection = (direction + Vector3.down * 0.12f).normalized;
            if (thumbProximal != null && thumbIntermediate != null)
                AimWorld(thumbProximal, thumbIntermediate, thumbDirection);
            if (thumbIntermediate != null && thumbDistal != null)
                AimWorld(thumbIntermediate, thumbDistal, (direction + Vector3.down * 0.45f).normalized);
        }

        private void ApplyPosture(string posture, float snap)
        {
            _posture = posture ?? "standing";
            float height;
            float center;
            Vector3 capsuleRotation = Vector3.zero;
            Color color;

            if (string.Equals(_posture, "sitting", StringComparison.OrdinalIgnoreCase))
            {
                height = 1.0f;
                center = 0.5f;
                color = new Color(0.34f, 0.55f, 0.78f);
            }
            else if (string.Equals(_posture, "lying", StringComparison.OrdinalIgnoreCase))
            {
                height = 1.6f;
                center = 0.28f;
                capsuleRotation = new Vector3(0f, 0f, 90f);
                color = new Color(0.56f, 0.44f, 0.72f);
            }
            else if (string.Equals(_posture, "leaning", StringComparison.OrdinalIgnoreCase))
            {
                height = 1.6f;
                center = 0.8f;
                capsuleRotation = new Vector3(8f, 0f, 0f);
                color = new Color(0.78f, 0.58f, 0.34f);
            }
            else
            {
                height = 1.7f;
                center = 0.85f;
                color = new Color(0.36f, 0.68f, 0.66f);
            }

            _capsule.localScale = new Vector3(0.36f, height * 0.5f, 0.36f);
            _capsule.localPosition = new Vector3(0f, center, 0f);
            _capsule.localRotation = Quaternion.Euler(capsuleRotation);
            _marker.localPosition = new Vector3(0f, height - 0.12f, 0.14f);
            _marker.localScale = Vector3.one * 0.16f;

            if (_material == null) return;
            if (_material.HasProperty("_BaseColor")) _material.SetColor("_BaseColor", ColorUtil.ToLinear(color));
            else _material.color = ColorUtil.ToLinear(color);
        }

        public void SetVisible(bool visible)
        {
            if (_root != null) _root.gameObject.SetActive(visible);
        }

        public void Dispose()
        {
            // Destroying the character root also destroys the VRM instance, whose OnDestroy
            // releases the runtime-created meshes, materials and textures.
            if (_root != null) UnityEngine.Object.Destroy(_root.gameObject);
            foreach (GltfImport import in _clipImports)
                if (import != null) import.Dispose();
            _clipImports.Clear();
            foreach (RuntimeGltfInstance instance in _clipVrmInstances)
                if (instance != null && instance.Root != null) UnityEngine.Object.Destroy(instance.Root);
            _clipVrmInstances.Clear();
            _externalClips.Clear();
            _clipMap = null;
            _performances = null;
            _activeClip = null;
            _clipActive = false;
            _avatarInstance = null;
            _avatar = null;
            _animator = null;
            _hips = null;
            _vrm0Face = null;
            _vrm10Face = null;
            _rawFace = null;
            _vrm0CustomKeys.Clear();
            _vrm10CustomKeys.Clear();
            _hasAvatar = false;
        }
    }
}
