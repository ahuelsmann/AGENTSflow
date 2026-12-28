extends Node3D

## Deterministic capture and telemetry harness for the Orbital Maintenance Hangar Pilot.
## Usage:
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=close    --out=path/to/close.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=wide     --out=path/to/wide.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=elevated --out=path/to/elevated.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=portal   --out=path/to/portal.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=wide --fixture=broken --out=path/to/broken.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . --write-movie path/to/clip.avi --fixed-fps 30 --quit-after 600 -- --shot=clip

const WARMUP_FRAMES := 12
const SAMPLE_FRAMES := 24
const DEFAULT_CLIP_FRAMES := 600

var _shot: String = "wide"
var _fixture: String = "baseline"
var _out_path: String = ""
var _clip_frames: int = DEFAULT_CLIP_FRAMES
var _frame_count: int = 0
var _clip_frame_index: int = 0
var _last_tick_usec: int = 0
var _frame_times_ms: Array[float] = []
var _capture_mode: bool = false
var _telemetry_emitted: bool = false
var _cam_path: Camera3D = null


func _ready() -> void:
	_parse_cli_args()
	_apply_fixture(_fixture)
	_activate_camera(_shot)
	_last_tick_usec = Time.get_ticks_usec()
	if _shot == "clip":
		_update_camera_path(0)


func _parse_cli_args() -> void:
	var all_args: PackedStringArray = OS.get_cmdline_user_args()
	if all_args.is_empty():
		all_args = OS.get_cmdline_args()

	for arg in all_args:
		if arg.begins_with("--shot="):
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


func _apply_fixture(fixture_name: String) -> void:
	if fixture_name != "broken":
		return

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
	if _capture_mode and _shot == "clip" and not _telemetry_emitted:
		_emit_telemetry()


func _smoothstep01(t: float) -> float:
	var x := clampf(t, 0.0, 1.0)
	return x * x * (3.0 - 2.0 * x)


func _update_camera_path(frame_idx: int) -> void:
	if _cam_path == null:
		_cam_path = get_node_or_null("Cameras/CameraPath") as Camera3D
		if _cam_path == null:
			return

	var max_idx := float(maxi(_clip_frames - 1, 1))
	var progress := clampf(float(frame_idx) / max_idx, 0.0, 1.0)

	# 4 keyframed segments across 600 frames (20.0s @ 30 FPS):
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
