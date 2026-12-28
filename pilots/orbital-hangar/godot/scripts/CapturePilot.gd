extends Node3D

## Deterministic capture, benchmark, and telemetry harness for the Orbital Maintenance Hangar Pilot.
## Usage:
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=close    --out=path/to/close.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=wide     --out=path/to/wide.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=elevated --out=path/to/elevated.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=portal   --out=path/to/portal.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=wide --fixture=broken --out=path/to/broken.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . --write-movie path/to/clip.avi --fixed-fps 30 --quit-after 600 -- --shot=clip
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --mode=bench --bench-frames=120 --warmup-frames=20
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --mode=bench --fixture=degraded --bench-frames=120 --warmup-frames=20

const WARMUP_FRAMES := 12
const SAMPLE_FRAMES := 24
const DEFAULT_CLIP_FRAMES := 600
const DEFAULT_BENCH_WARMUP_FRAMES := 20
const DEFAULT_BENCH_SAMPLE_FRAMES := 120

var _mode: String = "capture"
var _shot: String = "wide"
var _fixture: String = "baseline"
var _out_path: String = ""
var _clip_frames: int = DEFAULT_CLIP_FRAMES
var _bench_warmup_frames: int = DEFAULT_BENCH_WARMUP_FRAMES
var _bench_frames: int = DEFAULT_BENCH_SAMPLE_FRAMES
var _frame_count: int = 0
var _clip_frame_index: int = 0
var _last_tick_usec: int = 0
var _frame_times_ms: Array[float] = []
var _cpu_process_times_ms: Array[float] = []
var _cpu_physics_times_ms: Array[float] = []
var _draw_call_samples: Array[int] = []
var _visible_tris_samples: Array[int] = []
var _vram_peak_mb: float = 0.0
var _capture_mode: bool = false
var _telemetry_emitted: bool = false
var _cam_path: Camera3D = null


func _ready() -> void:
	_parse_cli_args()
	_apply_fixture(_fixture)
	if _mode == "bench":
		DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
		_activate_camera("clip")
		_update_camera_path_progress(0.0)
	else:
		_activate_camera(_shot)
		if _shot == "clip":
			_update_camera_path(0)
	_last_tick_usec = Time.get_ticks_usec()


func _parse_cli_args() -> void:
	var all_args: PackedStringArray = OS.get_cmdline_user_args()
	if all_args.is_empty():
		all_args = OS.get_cmdline_args()

	for arg in all_args:
		if arg.begins_with("--mode="):
			_mode = arg.substr(7).strip_edges().to_lower()
			if _mode == "bench":
				_capture_mode = true
		elif arg.begins_with("--shot="):
			_shot = arg.substr(7).strip_edges().to_lower()
			_capture_mode = true
		elif arg.begins_with("--out="):
			_out_path = arg.substr(6).strip_edges()
			_capture_mode = true
		elif arg.begins_with("--fixture="):
			_fixture = arg.substr(10).strip_edges().to_lower()
		elif arg.begins_with("--clip-frames="):
			var parsed := arg.substr(14).strip_edges().to_int()
			if parsed > 0:
				_clip_frames = parsed
		elif arg.begins_with("--bench-frames="):
			var parsed_bench := arg.substr(15).strip_edges().to_int()
			if parsed_bench > 0:
				_bench_frames = parsed_bench
		elif arg.begins_with("--warmup-frames="):
			var parsed_warmup := arg.substr(16).strip_edges().to_int()
			if parsed_warmup >= 0:
				_bench_warmup_frames = parsed_warmup


func _apply_fixture(fixture_name: String) -> void:
	if fixture_name == "broken":
		var hero_tug := get_node_or_null("Hero/MaintenanceTug") as Node3D
		if hero_tug != null:
			hero_tug.visible = false

		for light_path in [
			"Lighting/OrbitalSunKey",
			"Lighting/OverheadWorkLightCenter",
			"Lighting/OverheadWorkLightPort",
			"Lighting/OverheadWorkLightStarboard",
		]:
			var light_node := get_node_or_null(light_path) as Node3D
			if light_node != null:
				light_node.visible = false
	elif fixture_name == "degraded":
		_apply_degraded_fixture()


func _force_shadow_casting(node: Node) -> void:
	if node is GeometryInstance3D:
		(node as GeometryInstance3D).cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_ON
	for child in node.get_children():
		_force_shadow_casting(child)


func _apply_degraded_fixture() -> void:
	var stress_root := Node3D.new()
	stress_root.name = "DegradedStressFixture"
	add_child(stress_root)

	var tug_scene := load("res://assets/hero_maintenance_tug_lod0.glb") as PackedScene
	var pod_scene := load("res://assets/equip_coolant_pod_lod0.glb") as PackedScene

	# Instantiate 120 high-detail LOD0 shadow-casting copies across the hangar bay
	# (60 hero maintenance tugs + 60 coolant pods) so draw calls and GPU frame time spike deterministically.
	var cols := 12
	var rows := 10
	var idx := 0
	for r in range(rows):
		for c in range(cols):
			var src_scene: PackedScene = tug_scene if (idx % 2 == 0) else pod_scene
			if src_scene != null:
				var inst := src_scene.instantiate() as Node3D
				if inst != null:
					var x := -10.0 + float(c) * (20.0 / float(cols - 1))
					var z := -5.5 + float(r) * (10.5 / float(rows - 1))
					var y := 0.0 if (idx % 2 == 0) else 0.15
					inst.position = Vector3(x, y, z)
					inst.rotation_degrees = Vector3(0.0, float((idx * 37) % 360), 0.0)
					inst.scale = Vector3(0.55, 0.55, 0.55) if (idx % 2 == 0) else Vector3(0.85, 0.85, 0.85)
					_force_shadow_casting(inst)
					stress_root.add_child(inst)
			idx += 1

	# Add 6 extra dynamic shadow-casting OmniLights to amplify shadow-pass overhead.
	var light_positions := [
		Vector3(-8.0, 5.2, -3.2),
		Vector3(-3.0, 5.2, 2.8),
		Vector3(2.5, 5.2, -3.2),
		Vector3(8.0, 5.2, 2.8),
		Vector3(-5.5, 4.0, 0.0),
		Vector3(5.5, 4.0, 0.0),
	]
	for i in range(light_positions.size()):
		var omni := OmniLight3D.new()
		omni.name = "DegradedShadowLight_%d" % i
		omni.position = light_positions[i]
		omni.light_color = Color(1.0, 0.9, 0.78, 1.0)
		omni.light_energy = 1.6
		omni.omni_range = 16.0
		omni.shadow_enabled = true
		omni.shadow_blur = 1.8
		stress_root.add_child(omni)


func _activate_camera(shot_name: String) -> void:
	var cam_map := {
		"close": "Cameras/CameraClose",
		"wide": "Cameras/CameraWide",
		"elevated": "Cameras/CameraElevated",
		"portal": "Cameras/CameraPortal",
		"clip": "Cameras/CameraPath",
	}
	var target_path: String = cam_map.get(shot_name, "Cameras/CameraWide")
	var cam := get_node_or_null(target_path) as Camera3D
	if cam != null:
		cam.current = true
		if shot_name == "clip":
			_cam_path = cam


func _process(delta: float) -> void:
	if not _capture_mode:
		return

	var now_usec := Time.get_ticks_usec()
	var wall_ms := float(now_usec - _last_tick_usec) / 1000.0
	_last_tick_usec = now_usec

	_frame_count += 1

	if _mode == "bench":
		if _frame_count <= _bench_warmup_frames:
			# Prime shader pipelines and shadow maps across the start of CameraPath
			var warm_progress := clampf(float(_frame_count - 1) / float(maxi(_bench_warmup_frames, 1)) * 0.15, 0.0, 0.15)
			_update_camera_path_progress(warm_progress)
			return

		var sample_idx := _frame_count - _bench_warmup_frames - 1
		if sample_idx < _bench_frames:
			var progress := float(sample_idx) / float(maxi(_bench_frames - 1, 1))
			_update_camera_path_progress(progress)

			_frame_times_ms.append(wall_ms)
			_cpu_process_times_ms.append(Performance.get_monitor(Performance.TIME_PROCESS) * 1000.0)
			_cpu_physics_times_ms.append(Performance.get_monitor(Performance.TIME_PHYSICS_PROCESS) * 1000.0)
			_draw_call_samples.append(int(Performance.get_monitor(Performance.RENDER_TOTAL_DRAW_CALLS_IN_FRAME)))
			_visible_tris_samples.append(int(Performance.get_monitor(Performance.RENDER_TOTAL_PRIMITIVES_IN_FRAME)))
			var current_vram_mb := Performance.get_monitor(Performance.RENDER_VIDEO_MEM_USED) / (1024.0 * 1024.0)
			if current_vram_mb > _vram_peak_mb:
				_vram_peak_mb = current_vram_mb

		if _frame_count >= _bench_warmup_frames + _bench_frames:
			set_process(false)
			_emit_bench_telemetry()
			get_tree().quit(0)
		return

	if _shot == "clip":
		if _frame_count > WARMUP_FRAMES and wall_ms > 0.0:
			_frame_times_ms.append(wall_ms)
		_update_camera_path(_clip_frame_index)
		_clip_frame_index += 1
		if _clip_frame_index >= _clip_frames and not _telemetry_emitted:
			_emit_telemetry()
		return

	if _frame_count > WARMUP_FRAMES:
		_frame_times_ms.append(delta * 1000.0)

	if _frame_count >= WARMUP_FRAMES + SAMPLE_FRAMES:
		set_process(false)
		call_deferred("_capture_and_quit")


func _exit_tree() -> void:
	if _capture_mode and _mode != "bench" and _shot == "clip" and not _telemetry_emitted:
		_emit_telemetry()


func _smoothstep01(t: float) -> float:
	var x := clampf(t, 0.0, 1.0)
	return x * x * (3.0 - 2.0 * x)


func _update_camera_path(frame_idx: int) -> void:
	var max_idx := float(maxi(_clip_frames - 1, 1))
	var progress := clampf(float(frame_idx) / max_idx, 0.0, 1.0)
	_update_camera_path_progress(progress)


func _update_camera_path_progress(progress: float) -> void:
	if _cam_path == null:
		_cam_path = get_node_or_null("Cameras/CameraPath") as Camera3D
		if _cam_path == null:
			return

	progress = clampf(progress, 0.0, 1.0)

	# 4 keyframed segments across CameraPath:
	# 0.00 - 0.25: Wide establishing sweep
	# 0.25 - 0.50: Hero maintenance tug close orbit (LOD0 detail)
	# 0.50 - 0.75: Gantry & equipment elevated pullback (LOD transitions)
	# 0.75 - 1.00: Orbital portal vista toward planetary limb
	var pos: Vector3
	var target: Vector3
	var fov: float

	if progress < 0.25:
		var t := _smoothstep01(progress / 0.25)
		pos = Vector3(8.6, 3.65, 6.2).lerp(Vector3(3.4, 2.35, 5.15), t)
		target = Vector3(-1.2, 1.45, -1.5).lerp(Vector3(-1.2, 1.35, -0.35), t)
		fov = lerpf(48.0, 42.0, t)
	elif progress < 0.50:
		var t := _smoothstep01((progress - 0.25) / 0.25)
		pos = Vector3(3.4, 2.35, 5.15).lerp(Vector3(-3.4, 2.15, 4.9), t)
		target = Vector3(-1.2, 1.35, -0.35).lerp(Vector3(-1.2, 1.30, -0.20), t)
		fov = lerpf(42.0, 44.0, t)
	elif progress < 0.75:
		var t := _smoothstep01((progress - 0.50) / 0.25)
		pos = Vector3(-3.4, 2.15, 4.9).lerp(Vector3(-9.2, 5.55, 6.0), t)
		target = Vector3(-1.2, 1.30, -0.20).lerp(Vector3(0.6, 1.4, -1.4), t)
		fov = lerpf(44.0, 52.0, t)
	else:
		var t := _smoothstep01((progress - 0.75) / 0.25)
		pos = Vector3(-9.2, 5.55, 6.0).lerp(Vector3(-4.8, 2.35, 5.1), t)
		target = Vector3(0.6, 1.4, -1.4).lerp(Vector3(0.4, 2.2, -14.0), t)
		fov = lerpf(52.0, 44.0, t)

	_cam_path.fov = fov
	_cam_path.look_at_from_position(pos, target, Vector3.UP)


func _percentile(sorted_vals: Array[float], pct: float) -> float:
	if sorted_vals.is_empty():
		return 0.0
	var idx := int(ceilf((pct / 100.0) * float(sorted_vals.size()))) - 1
	idx = clampi(idx, 0, sorted_vals.size() - 1)
	return sorted_vals[idx]


func _round3(v: float) -> float:
	return snappedf(v, 0.001)


func _emit_bench_telemetry() -> void:
	_telemetry_emitted = true

	var sorted_times := _frame_times_ms.duplicate()
	sorted_times.sort()
	var sorted_cpu := _cpu_process_times_ms.duplicate()
	sorted_cpu.sort()
	var sorted_phys := _cpu_physics_times_ms.duplicate()
	sorted_phys.sort()

	var total_ms := 0.0
	for t in sorted_times:
		total_ms += t
	var avg_ms := total_ms / float(maxi(sorted_times.size(), 1))

	var min_ms: float = float(sorted_times[0]) if not sorted_times.is_empty() else 0.0
	var max_ms: float = float(sorted_times[sorted_times.size() - 1]) if not sorted_times.is_empty() else 0.0
	var median_ms := _percentile(sorted_times, 50.0)
	var p95_ms := _percentile(sorted_times, 95.0)
	var p99_ms := _percentile(sorted_times, 99.0)

	var draw_calls_max := 0
	for dc in _draw_call_samples:
		if dc > draw_calls_max:
			draw_calls_max = dc

	var visible_tris_max := 0
	for tri in _visible_tris_samples:
		if tri > visible_tris_max:
			visible_tris_max = tri

	var rounded_frames: Array[float] = []
	rounded_frames.resize(_frame_times_ms.size())
	for i in range(_frame_times_ms.size()):
		rounded_frames[i] = _round3(_frame_times_ms[i])

	var vp_size := get_viewport().get_visible_rect().size
	var renderer_name := "%s (%s)" % [
		RenderingServer.get_current_rendering_method(),
		RenderingServer.get_current_rendering_driver_name(),
	]

	var payload := {
		"mode": "bench",
		"fixture": _fixture,
		"resolution": "%dx%d" % [int(vp_size.x), int(vp_size.y)],
		"warmup_frames": _bench_warmup_frames,
		"frame_count": _frame_times_ms.size(),
		"median_ms": _round3(median_ms),
		"p95_ms": _round3(p95_ms),
		"p99_ms": _round3(p99_ms),
		"min_ms": _round3(min_ms),
		"max_ms": _round3(max_ms),
		"avg_ms": _round3(avg_ms),
		"cpu_process_median_ms": _round3(_percentile(sorted_cpu, 50.0)),
		"cpu_process_p95_ms": _round3(_percentile(sorted_cpu, 95.0)),
		"cpu_physics_median_ms": _round3(_percentile(sorted_phys, 50.0)),
		"cpu_physics_p95_ms": _round3(_percentile(sorted_phys, 95.0)),
		"vram_peak_mb": snappedf(_vram_peak_mb, 0.1),
		"draw_calls_max": draw_calls_max,
		"visible_tris_max": visible_tris_max,
		"renderer_name": renderer_name,
		"gpu_adapter_name": RenderingServer.get_video_adapter_name(),
		"gpu_adapter_vendor": RenderingServer.get_video_adapter_vendor(),
		"frame_times_ms": rounded_frames,
	}

	print("PILOT_BENCH_JSON=" + JSON.stringify(payload))


func _emit_telemetry() -> void:
	_telemetry_emitted = true

	var sorted_times := _frame_times_ms.duplicate()
	sorted_times.sort()

	var avg_ms := 0.0
	if not sorted_times.is_empty():
		var total := 0.0
		for t in sorted_times:
			total += t
		avg_ms = total / float(sorted_times.size())

	var median_ms := _percentile(sorted_times, 50.0)
	var p95_ms := _percentile(sorted_times, 95.0)
	var fps := 1000.0 / maxf(avg_ms, 0.001)

	var draw_calls := int(Performance.get_monitor(Performance.RENDER_TOTAL_DRAW_CALLS_IN_FRAME))
	var primitives := int(Performance.get_monitor(Performance.RENDER_TOTAL_PRIMITIVES_IN_FRAME))
	var vram_mb := Performance.get_monitor(Performance.RENDER_VIDEO_MEM_USED) / (1024.0 * 1024.0)
	var vp_size := get_viewport().get_visible_rect().size

	print("PILOT_TELEMETRY shot=%s fixture=%s resolution=%dx%d fps=%.1f median_ms=%.2f p95_ms=%.2f avg_frame_ms=%.2f draw_calls=%d visible_tris=%d vram_mb=%.1f out=%s" % [
		_shot,
		_fixture,
		int(vp_size.x),
		int(vp_size.y),
		fps,
		median_ms,
		p95_ms,
		avg_ms,
		draw_calls,
		primitives,
		vram_mb,
		_out_path,
	])


func _capture_and_quit() -> void:
	await RenderingServer.frame_post_draw

	if not _out_path.is_empty():
		var img := get_viewport().get_texture().get_image()
		var err := img.save_png(_out_path)
		if err != OK:
			push_error("Failed to save capture PNG to %s (error=%d)" % [_out_path, err])
			get_tree().quit(1)
			return

	_emit_telemetry()
	get_tree().quit(0)
