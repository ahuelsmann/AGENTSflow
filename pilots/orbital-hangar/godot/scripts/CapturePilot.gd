extends Node3D

## Deterministic capture and telemetry harness for the Orbital Maintenance Hangar Pilot.
## Usage:
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=close --out=path/to/close.png
##   Godot_v4.7.2-stable_mono_win64_console.exe --path . -- --shot=wide  --out=path/to/wide.png

const WARMUP_FRAMES := 12
const SAMPLE_FRAMES := 12

var _shot: String = "wide"
var _out_path: String = ""
var _frame_count: int = 0
var _frame_times_ms: Array[float] = []
var _capture_mode: bool = false


func _ready() -> void:
	_parse_cli_args()
	_activate_camera(_shot)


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


func _activate_camera(shot_name: String) -> void:
	var cam_close := get_node_or_null("Cameras/CameraClose") as Camera3D
	var cam_wide := get_node_or_null("Cameras/CameraWide") as Camera3D
	if shot_name == "close" and cam_close != null:
		cam_close.current = true
	elif cam_wide != null:
		cam_wide.current = true


func _process(delta: float) -> void:
	if not _capture_mode:
		return

	_frame_count += 1
	if _frame_count > WARMUP_FRAMES:
		_frame_times_ms.append(delta * 1000.0)

	if _frame_count >= WARMUP_FRAMES + SAMPLE_FRAMES:
		set_process(false)
		call_deferred("_capture_and_quit")


func _capture_and_quit() -> void:
	await RenderingServer.frame_post_draw

	var avg_ms := 0.0
	if not _frame_times_ms.is_empty():
		var total := 0.0
		for t in _frame_times_ms:
			total += t
		avg_ms = total / float(_frame_times_ms.size())
	var fps := 1000.0 / maxf(avg_ms, 0.001)

	var draw_calls := int(Performance.get_monitor(Performance.RENDER_TOTAL_DRAW_CALLS_IN_FRAME))
	var primitives := int(Performance.get_monitor(Performance.RENDER_TOTAL_PRIMITIVES_IN_FRAME))
	var vram_mb := Performance.get_monitor(Performance.RENDER_VIDEO_MEM_USED) / (1024.0 * 1024.0)
	var vp_size := get_viewport().get_visible_rect().size

	if not _out_path.is_empty():
		var img := get_viewport().get_texture().get_image()
		var err := img.save_png(_out_path)
		if err != OK:
			push_error("Failed to save capture PNG to %s (error=%d)" % [_out_path, err])
			get_tree().quit(1)
			return

	print("PILOT_TELEMETRY shot=%s resolution=%dx%d fps=%.1f avg_frame_ms=%.2f draw_calls=%d visible_tris=%d vram_mb=%.1f out=%s" % [
		_shot,
		int(vp_size.x),
		int(vp_size.y),
		fps,
		avg_ms,
		draw_calls,
		primitives,
		vram_mb,
		_out_path,
	])
	get_tree().quit(0)
