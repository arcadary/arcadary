extends Node


func _ready() -> void:
	run.call_deferred()


func run() -> void:
	var tree := get_tree()
	if OS.get_cmdline_user_args().has("--smoke-c64-controls"):
		await tree.process_frame
		await wait_for_library()
		if await check_c64_controls(tree.current_scene):
			print("C64 Controls smoke passed.")
			tree.quit()
		return
	if OS.get_cmdline_user_args().has("--smoke-manage-release"):
		await tree.process_frame
		await wait_for_library()
		if await check_manage_release(tree.current_scene, get_window()):
			print("Manage release smoke passed.")
			tree.quit()
		return
	seed_gallery_artwork()
	await tree.process_frame
	var launcher := tree.current_scene
	var viewport := get_window()
	if DisplayServer.get_name() == "headless":
		viewport.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_IGNORE
		viewport.content_scale_size = Vector2i(1280, 720)
		await tree.process_frame
	await wait_for_library()
	var first := viewport.gui_get_focus_owner() as Button
	if not check(is_instance_valid(first) and first.text == "A Incompatible Fixture",
			"the real launcher opens the Library with the first fixture focused"):
		return
	var library := scroll_ancestor(first)
	var first_tile := first.name
	if not await check_library_controls(launcher, viewport):
		return
	launcher.find_child("AllGames", true, false).get_node(NodePath(String(first_tile))).grab_focus()
	await tree.process_frame
	await tree.process_frame
	library.scroll_vertical = 24
	if not check(library.scroll_vertical == 24, "the Library can scroll before opening game details"):
		return
	await tap(JOY_BUTTON_A)
	if not check(button_named(launcher, "Game Info") != null and button_named(launcher, "Playthrough") == null,
			"a game with only an SNES playthrough and no owned SNES release keeps the Playthrough tab hidden"):
		return
	var settings := launcher.find_child("SettingsScreen", true, false) as Control
	var info_focus := viewport.gui_get_focus_owner()
	await tap(JOY_BUTTON_START)
	if not check(settings.is_visible_in_tree() and button_named(launcher, "Game Info") == null,
			"Menu opens Arcadary Settings from Game Info"):
		return
	await tap(JOY_BUTTON_B)
	if not check(not settings.is_visible_in_tree() and viewport.gui_get_focus_owner() == info_focus,
			"Back from Settings restores focus on Game Info"):
		return

	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	if not check(default_marker_on(viewport.gui_get_focus_owner()) and label_shown(launcher, "Set default"),
			"the automatic launch release can be set explicitly"):
		return
	await tap(JOY_BUTTON_Y)
	if not check(default_marker_on(viewport.gui_get_focus_owner()) and not label_shown(launcher, "Set default"),
			"setting the automatic release as default keeps its launch marker and clears the action"):
		return
	await tap(JOY_BUTTON_DPAD_DOWN)
	var alternate := viewport.gui_get_focus_owner() as Button
	if not check(alternate != null and alternate.accessibility_name == "Europe",
			"Releases focuses the second owned copy"):
		return
	var chevron := button_named(alternate.get_parent(), "Manage release")
	if not check(chevron != null, "an installed cartridge has a release management chevron"):
		return
	await click_at(chevron.get_global_rect().get_center())
	var manage := launcher.find_child("ManagePopup", true, false) as Control
	if not check(manage.is_visible_in_tree() and viewport.gui_get_focus_owner() == button_named(manage, "Remove release")
			and button_named(manage, "Manage disks") == null, "the cartridge chevron opens a menu with only Remove release"):
		return
	await tap(JOY_BUTTON_B)
	if not check(viewport.gui_get_focus_owner() == alternate, "Back from the menu restores the cartridge release"):
		return
	await hold_key(KEY_F1, true)
	await hold_key(KEY_F1, false)
	if not check(settings.is_visible_in_tree(), "F1 opens Settings from Releases"):
		return
	await tap(JOY_BUTTON_B)
	if not check(viewport.gui_get_focus_owner() == alternate, "Back from Settings restores the focused release"):
		return
	var explanation := "Needs attention on Steam Deck. The title screen flickers."
	if not check(label_shown(alternate.get_parent(), explanation) and label_shown(alternate.get_parent(), "Unverified")
			and label_shown(button_named(launcher, "USA").get_parent(), "Verified")
			and alternate.accessibility_description.contains("The title screen flickers."),
			"the affected release shows its compatibility reason and each installed copy shows verification"):
		return
	if not check(label_shown(launcher, "All releases") and label_shown(launcher, "Set default")
			and button_named(launcher, "Region 0") == null and button_named(launcher, "Releases").text == "Releases"
			and release_legend(launcher, false, false), "installed rows without video icons show only the default key"):
		return
	if not check(default_marker_on(button_named(launcher, "USA")) and not label_shown(button_named(launcher, "USA").get_parent(), "Default"),
			"the default marker stays on the launch copy while the second release has focus"):
		return
	await tap(JOY_BUTTON_X)
	await tree.process_frame
	var expanded := viewport.gui_get_focus_owner()
	if not check(release_legend(launcher, false, true),
			"a replay on an offscreen uninstalled release adds only Play from here"):
		return
	if not check(expanded.accessibility_name == "NES · Europe" and label_shown(launcher, "Installed only")
			and expanded.size.y > 53 and button_named(launcher, "USA").size.y == 53
			and scroll_ancestor(expanded).scroll_vertical == 0,
			"X expands all known releases without moving off the selected installed copy"):
		return
	if not await check_release_names(launcher, viewport, expanded):
		return
	await tap(JOY_BUTTON_DPAD_DOWN)
	var unowned := viewport.gui_get_focus_owner() as Button
	await tap(JOY_BUTTON_Y)
	await tap(JOY_BUTTON_A)
	await tap(JOY_BUTTON_DPAD_RIGHT)
	if not check(unowned == viewport.gui_get_focus_owner() and unowned.accessibility_name == "NES · Region 0"
			and not label_shown(launcher, "Play") and not label_shown(launcher, "Set default")
			and not label_shown(launcher, "Manage"),
			"an uninstalled row can be inspected without offering play, default or management actions"):
		return
	await tap(JOY_BUTTON_X)
	if not check(viewport.gui_get_focus_owner().accessibility_name == "USA" and button_named(launcher, "Region 0") == null
			and release_legend(launcher, false, false),
			"filtering out the focused uninstalled copy falls back to the installed default"):
		return
	await tap(JOY_BUTTON_DPAD_DOWN)
	await tap(JOY_BUTTON_X)
	var releases := scroll_ancestor(viewport.gui_get_focus_owner())
	releases.scroll_vertical = 40
	await tree.process_frame
	var saved_offset := releases.scroll_vertical
	var old_viewport := releases.get_instance_id()
	var heading := releases.find_child("ReleaseHeading", true, false) as Control
	if not check(is_equal_approx(heading.global_position.y, releases.global_position.y)
			and heading.get_global_rect().end.y <= viewport.gui_get_focus_owner().global_position.y
			and heading.get_global_rect().end.x <= releases.get_global_rect().end.x
			and not releases.is_ancestor_of(launcher.find_child("ReleaseLegend", true, false)),
			"the system heading stays pinned and the legend remains outside the scroll area"):
		return
	var covered := heading.get_global_rect().intersection(button_named(launcher, "USA").get_global_rect())
	var focused := viewport.gui_get_focus_owner()
	var launches := fixture_data().path_join("launches.jsonl")
	if not check(covered.has_area() and not FileAccess.file_exists(launches),
			"the pinned header covers part of an installed release before any launch"):
		return
	await click_at(covered.get_center())
	if not check(viewport.gui_get_focus_owner() == focused and not FileAccess.file_exists(launches),
			"clicking the pinned heading neither focuses nor launches the covered release"):
		return
	await click_at(covered.get_center(), MOUSE_BUTTON_WHEEL_DOWN)
	if not check(releases.scroll_vertical > saved_offset, "the mouse wheel still scrolls over a pinned heading"):
		return
	releases.scroll_vertical = saved_offset
	await tree.process_frame
	var visible_row := button_named(launcher, "Region 0")
	await click_at(visible_row.get_global_rect().get_center())
	if not check(viewport.gui_get_focus_owner() == visible_row, "an uncovered release still accepts clicks"):
		return
	await tap(JOY_BUTTON_DPAD_UP)
	await tap(JOY_BUTTON_Y)
	var selected := viewport.gui_get_focus_owner() as Button
	var refreshed := scroll_ancestor(selected)
	if not check(selected != null and selected.accessibility_name == "NES · Europe"
			and default_marker_on(selected) and refreshed != null and refreshed.get_instance_id() != old_viewport
			and saved_offset > 0 and refreshed.scroll_vertical == saved_offset,
			"Y moves the only launch marker and preserves Releases focus and scroll offset"):
		return

	await tap(JOY_BUTTON_B)
	await tree.process_frame
	await tree.process_frame
	var restored := viewport.gui_get_focus_owner()
	if not check(restored != null and restored.name == first_tile and library.scroll_vertical == 24,
			"B restores the same Library tile and scroll offset"):
		return
	for _row in range(3):
		await tap(JOY_BUTTON_DPAD_DOWN)
	var lower_tile := viewport.gui_get_focus_owner().name
	library.scroll_vertical += 16
	var library_offset := library.scroll_vertical
	if not check(lower_tile != first_tile and library_offset > 24, "the D-pad reaches a lower Library row"):
		return
	var picker := launcher.find_child("SystemPicker", true, false) as Control
	await tree.process_frame
	await tree.process_frame
	if not check(absf(picker.get_global_rect().get_center().y - library.global_position.y - 30) <= 2
			and library.get_global_rect().encloses(picker.get_global_rect()),
			"the system picker stays pinned below the header while browsing lower rows"):
		return
	var original_tile := viewport.gui_get_focus_owner()
	await tap(JOY_BUTTON_A)
	button_named(launcher, "Releases").pressed.emit()
	var only_copy := viewport.gui_get_focus_owner()
	await tap(JOY_BUTTON_X)
	if not check(only_copy == viewport.gui_get_focus_owner() and not label_shown(launcher, "All releases")
			and not label_shown(launcher, "Installed only") and not label_shown(launcher, "X"),
			"a game with every release installed hides the X action and ignores the shortcut"):
		return
	await tap(JOY_BUTTON_B)
	if not check(is_instance_valid(original_tile) and original_tile.has_focus(),
			"Back restores the existing tile before the background refresh"):
		return
	await tree.process_frame
	var lower_restored := viewport.gui_get_focus_owner()
	if not check(lower_restored != null and lower_restored.name == lower_tile and library.scroll_vertical == library_offset
			and library.get_global_rect().intersects(lower_restored.get_global_rect()),
			"B restores the same visible tile and scroll offset on a lower Library row"):
		return
	# Reopen immediately, before the next frame can publish a completed read.
	(lower_restored as Button).pressed.emit()
	for _frame in 5:
		await tree.process_frame
	if not check(is_instance_valid(lower_restored) and not lower_restored.is_visible_in_tree()
			and button_named(launcher, "Game Info") != null,
			"reopening details defers the pending Library rebuild without stealing focus"):
		return
	var fixture := fixture_document(lower_tile)
	var original := FileAccess.get_file_as_string(fixture)
	var parts := original.split("\n", true, 1)
	if not check(parts.size() == 2, "the smoke can simulate a catalog update while details are open"):
		return
	var renamed: Dictionary = JSON.parse_string(parts[1])
	renamed["title"] = "0 Reordered Library Fixture"
	var update := FileAccess.open(fixture, FileAccess.WRITE)
	update.store_string(parts[0] + "\n" + JSON.stringify(renamed))
	update.close()
	await return_to_updated_grid(launcher.find_child("AllGames", true, false))
	var moved := viewport.gui_get_focus_owner()
	if not check(moved != null and moved.name == lower_tile and library.scroll_vertical < library_offset
			and library.get_global_rect().intersects(moved.get_global_rect()),
			"B reveals the same focused tile when its catalog title moves it above the old viewport"):
		return
	await tap(JOY_BUTTON_A)
	update = FileAccess.open(fixture, FileAccess.WRITE)
	update.store_string(original)
	update.close()
	await return_to_updated_grid(launcher.find_child("AllGames", true, false))
	for _row in range(3):
		await tap(JOY_BUTTON_DPAD_UP)

	await tap(JOY_BUTTON_DPAD_RIGHT)
	var second_game := viewport.gui_get_focus_owner() as Button
	if not check(is_instance_valid(second_game) and second_game.text == "B Compatible Fixture",
			"back returns to the Library and D-pad selects the second game"):
		return
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_A)
	if not await check_game_info(launcher):
		return
	if not check(is_instance_valid(button_named(launcher, "Sample play")), "a sample has its own tab label"):
		return
	await tap(JOY_BUTTON_LEFT_SHOULDER)
	if not check(release_legend(launcher, true, false), "a recorded sample adds only Recorded here"):
		return
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	var sample_deadline := Time.get_ticks_msec() + 8000
	while visible_video(launcher) == null and Time.get_ticks_msec() < sample_deadline:
		await tree.process_frame
	if not check(visible_video(launcher) != null and not label_shown(launcher, "LT")
			and not label_shown(launcher, "RT") and label_shown(launcher, "Chapters") and label_shown(launcher, "(1)")
			and viewport.gui_get_focus_owner().accessibility_description.begins_with("Chapter 1,"),
			"a single-segment sample autoplays and lists its chapter without a system picker"):
		return
	var sample_video := visible_video(launcher)
	var sample_focus := viewport.gui_get_focus_owner()
	await tap(JOY_BUTTON_START)
	if not check(settings.is_visible_in_tree() and not sample_video.is_visible_in_tree(),
			"Menu opens Settings from Playthrough"):
		return
	await tap(JOY_BUTTON_B)
	if not check(visible_video(launcher) == sample_video and viewport.gui_get_focus_owner() == sample_focus,
			"Back from Settings restores the current video and focus"):
		return
	await tap(JOY_BUTTON_X)
	var sample_savepoint := launcher.find_child("SavepointPanel", true, false) as Control
	if not check(not sample_savepoint.is_visible_in_tree() and not label_shown(launcher, "Play from here")
			and label_shown(launcher, "Mute"), "controller X leaves the sample unmuted and opens no savepoint"):
		return
	await hold_key(KEY_X, true)
	await hold_key(KEY_X, false)
	if not check(not sample_savepoint.is_visible_in_tree() and label_shown(launcher, "Mute"),
			"keyboard X leaves the sample unmuted and opens no savepoint"):
		return
	await tap(JOY_BUTTON_Y)
	if not check(label_shown(launcher, "Unmute"), "controller Y mutes the sample"):
		return
	await hold_key(KEY_Y, true)
	await hold_key(KEY_Y, false)
	if not check(label_shown(launcher, "Mute"), "keyboard Y unmutes the sample"):
		return
	await tap(JOY_BUTTON_B)
	await tap(JOY_BUTTON_DPAD_LEFT)
	await tap(JOY_BUTTON_A)
	var tab := button_named(launcher, "Playthrough")
	if not check(is_instance_valid(tab), "the NES playthrough makes its tab visible"):
		return
	if not await check_gallery_systems(launcher, viewport):
		return
	await tap(JOY_BUTTON_LEFT_SHOULDER)
	var nes_row := viewport.gui_get_focus_owner() as Button
	if not check(release_legend(launcher, true, true), "the legend covers icons on other installed releases"):
		return
	if not check(nes_row.accessibility_name == "NES · USA" and label_shown(launcher, "All releases")
			and button_named(launcher, "NES · Europe") == null and button_named(launcher, "Atari 7800 · Europe") == null,
			"opening a different game resets Releases to installed copies"):
		return
	await tap(JOY_BUTTON_X)
	nes_row = viewport.gui_get_focus_owner() as Button
	var sequence := []
	for node in scroll_ancestor(nes_row).find_children("*", "", true, false):
		if node is Label and (node.text in ["NES", "Atari 7800", "Super NES"] or node.text.contains(" owned · ")):
			sequence.append(node)
		elif node is Button and node.focus_mode != Control.FOCUS_NONE:
			sequence.append(node)
	sequence.sort_custom(func(a, b): return a.global_position.y < b.global_position.y)
	sequence = sequence.map(func(node): return node.text if node is Label else node.accessibility_name)
	if not check(sequence == ["NES", "NES · USA", "NES · Europe",
			"Atari 7800", "Atari 7800 · USA", "Atari 7800 · Europe", "Super NES", "Super NES · Japan"],
			"known releases are grouped by system without a count summary"):
		return
	await tap(JOY_BUTTON_DPAD_DOWN)
	if not check(release_legend(launcher, true, true), "focusing a row without media keeps both legend entries"):
		return
	await tap(JOY_BUTTON_DPAD_DOWN)
	var atari_row := viewport.gui_get_focus_owner() as Button
	if not check(nes_row.accessibility_name == "NES · USA" and atari_row.accessibility_name == "Atari 7800 · USA"
			and not nes_row.accessibility_description.contains("Recorded on this release")
			and atari_row.accessibility_description.contains("Recorded on this release")
			and atari_row.accessibility_description.contains("Play from here is available"),
			"system headings distinguish both USA rows, with footage and replay attributed independently"):
		return
	await tap(JOY_BUTTON_Y)
	if not check((viewport.gui_get_focus_owner() as Button).accessibility_description.contains("Default for launch")
			and not label_shown(launcher, "Set default"), "Y changes the game-wide default to Atari"):
		return
	await tap(JOY_BUTTON_LEFT_SHOULDER)
	var system_label := launcher.find_child("PlaythroughSystem", true, false) as Label
	if not check(system_label != null and system_label.text == "7800 1/2"
			and button_named(launcher, "Atari opening") != null, "changing the launch default also changes the first video"):
		return
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 0.0)
	if not check(system_label.text == "NES", "LT wraps from the first Atari video to NES"):
		return
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	# Attempt Play with the missing ProSystem core; the runner checks the persisted launch record.
	await tap(JOY_BUTTON_A)
	await tap(JOY_BUTTON_DPAD_UP)
	await tap(JOY_BUTTON_DPAD_UP)
	await tap(JOY_BUTTON_Y)
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	if not check(button_named(launcher, "Game Info").button_pressed, "R1 wraps from Releases to Game Info"):
		return
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	system_label = launcher.find_child("PlaythroughSystem", true, false) as Label
	if not check(button_named(launcher, "Opening") != null and system_label.text == "NES"
			and label_shown(system_label.get_parent(), "LT") and label_shown(system_label.get_parent(), "RT"),
			"the Playthrough starts on the owned default system with a video switch hint"):
		return
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.6)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	var atari_opening := button_named(launcher, "Atari opening")
	if not check(atari_opening != null and viewport.gui_get_focus_owner() == atari_opening
			and not label_shown(launcher, "Play from here"),
			"one trigger press switches once and focuses the new system's first chapter"):
		return
	var atari_deadline := Time.get_ticks_msec() + 8000
	while not atari_opening.get_meta("playing", false) and Time.get_ticks_msec() < atari_deadline:
		await tree.process_frame
	if not check(atari_opening.get_meta("playing", false), "switching systems autoplays the new video"):
		return
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	var second_quest := button_named(launcher, "Atari second quest")
	if not check(second_quest != null and viewport.gui_get_focus_owner() == second_quest
			and system_label.text == "7800 2/2" and system_label.get_parent().get_global_rect().end.x <= viewport.get_visible_rect().end.x,
			"the second recording on the same Atari system has its own selectable video"):
		return
	atari_deadline = Time.get_ticks_msec() + 8000
	while not label_shown(launcher, "Play from here") and Time.get_ticks_msec() < atari_deadline:
		await tree.process_frame
	if not check(label_shown(launcher, "Play from here"), "the second Atari video offers its matching recording"):
		return
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	var opening := button_named(launcher, "Opening")
	var chapter_viewport := scroll_ancestor(opening)
	await tree.process_frame
	var frame := launcher.find_child("PlaythroughVideo", true, false) as Button
	var info := button_named(launcher, "Game Info")
	var releases_tab := button_named(launcher, "Releases")
	if not check(tab.button_pressed and info.global_position.x < tab.global_position.x
			and tab.global_position.x < releases_tab.global_position.x and not label_shown(launcher, "B Compatible Fixture")
			and label_shown(launcher, "Chapters") and label_shown(launcher, "(18)"),
			"Playthrough sits between Game Info and Releases with a chapter count and no repeated title"):
		return
	if not check(chapter_viewport != null and chapter_viewport.get_v_scroll_bar().max_value > chapter_viewport.size.y
			and chapter_viewport.scroll_vertical == 0 and viewport.gui_get_focus_owner() == opening
			and frame.size.x > chapter_viewport.size.x and absf(frame.size.x - frame.size.y * 4.0 / 3.0) <= 1.0
			and frame.get_global_rect().end.x < chapter_viewport.global_position.x
			and frame.global_position.y < chapter_viewport.global_position.y,
			"4:3 video and a separately scrollable chapter list open side by side"):
		return
	var long_chapter := button_named(launcher, "Chapter 17")
	var last := button_named(launcher, "Chapter 18")
	if not check(label_shown(long_chapter, "1:06:16") and label_shown(long_chapter, "1:22")
			and label_shown(last, "1:07:38") and label_shown(last, "0:52"),
			"hour timestamps and chapter lengths include the final chapter"):
		return
	var second := button_named(launcher, "Second chapter")
	if not check(is_instance_valid(second), "the Playthrough tab lists the fixture chapters"):
		return
	await move_axis(JOY_AXIS_RIGHT_X, 1.0)
	var scan := launcher.find_child("ScanOverlay", true, false) as Control
	if not check(scan.is_visible_in_tree() and (scan.get_child(0) as Label).text.contains("12× ▶▶  ·  muted")
			and viewport.gui_get_focus_owner() == opening, "the right stick winds at 12× without moving focus"):
		return
	await move_axis(JOY_AXIS_RIGHT_X, 0.0)
	await tap(JOY_BUTTON_DPAD_DOWN)
	if not check(viewport.gui_get_focus_owner() == second, "D-pad selects the second chapter"):
		return
	await tap(JOY_BUTTON_A)
	var video: TextureRect
	var deadline := Time.get_ticks_msec() + 8000
	while Time.get_ticks_msec() < deadline:
		video = visible_video(launcher)
		if video != null and second.get_meta("playing", false):
			break
		await tree.process_frame
	if not check(video != null and second.get_meta("playing", false) and label_shown(second, "▶")
			and label_shown(second, "0:01") and label_shown(opening, "01"),
			"the selected chapter decodes a 64 × 48 frame and shows the playing marker beside its timestamp"):
		return
	if not check(video.stretch_mode == TextureRect.STRETCH_SCALE and video.get_global_rect() == frame.get_global_rect(),
			"video scales to fill the 4:3 frame, including encodes with non-square pixels"):
		return
	if not OS.get_cmdline_user_args().has("--smoke-headless"):
		if not check(DisplayServer.get_name() != "headless", "a display is available for framebuffer readback"):
			return
		await RenderingServer.frame_post_draw
		if not check(has_video_colors(viewport, video), "the decoded fixture paints colored viewport pixels"):
			return

	await tap(JOY_BUTTON_DPAD_LEFT)
	var video_focus := viewport.gui_get_focus_owner()
	if not check(is_instance_valid(video_focus) and video_focus.name == "PlaythroughVideo", "D-pad left focuses the video"):
		return
	var paused := launcher.find_child("PausedIcon", true, false) as Control
	await tap(JOY_BUTTON_A)
	await tree.process_frame
	if not check(paused.is_visible_in_tree(), "A on the video pauses and shows the pause icon"):
		return
	await tap(JOY_BUTTON_Y)
	if not check(label_shown(launcher, "Unmute") and label_shown(launcher, "Play from here"),
			"Y mutes a recorded video and leaves X available for Play from here"):
		return
	await tap(JOY_BUTTON_X)
	var savepoint := launcher.find_child("SavepointPanel", true, false) as Control
	var unavailable := "The recording for this playthrough isn't available right now."
	deadline = Time.get_ticks_msec() + 4000
	while Time.get_ticks_msec() < deadline and not label_shown(launcher, unavailable):
		await tree.process_frame
	if not check(savepoint.is_visible_in_tree() and label_shown(launcher, "Creating your savepoint")
			and label_shown(launcher, unavailable),
			"X on a recorded playthrough opens the savepoint screen, which reports the unavailable recording"):
		return
	await tap(JOY_BUTTON_B)
	if not check(not savepoint.is_visible_in_tree() and paused.is_visible_in_tree()
			and viewport.gui_get_focus_owner() == video_focus,
			"B returns from the savepoint screen to the paused video"):
		return
	await tap(JOY_BUTTON_A)
	await tree.process_frame
	if not check(not paused.is_visible_in_tree(), "A on the paused video plays again"):
		return
	await tap(JOY_BUTTON_DPAD_RIGHT)
	if not check(viewport.gui_get_focus_owner() == second, "D-pad right returns to the chapter list"):
		return
	await hold_key(KEY_PERIOD, true)
	if not check(scan.is_visible_in_tree() and (scan.get_child(0) as Label).text.contains("4× ▶▶  ·  muted"),
			"holding fast-forward shows the muted 4× overlay"):
		return
	await hold_key(KEY_PERIOD, false)
	if not check(not scan.is_visible_in_tree(), "releasing fast-forward hides the overlay"):
		return

	var later := button_named(launcher, "Chapter 12")
	var video_rect := frame.get_global_rect()
	later.grab_focus()
	await tree.process_frame
	if not check(chapter_viewport.scroll_vertical > 0 and frame.get_global_rect() == video_rect,
			"moving down the chapter list leaves the video in place"):
		return
	tap(JOY_BUTTON_A)
	await hold_key(KEY_COMMA, true)
	deadline = Time.get_ticks_msec() + 4000
	var scan_text := scan.get_child(0) as Label
	while Time.get_ticks_msec() < deadline and not scan_text.text.begins_with("Chapter 11"):
		await tree.process_frame
	if not check(scan.is_visible_in_tree() and scan_text.text.begins_with("Chapter 11"),
			"holding rewind immediately after choosing a chapter scans back from that chapter"):
		return
	await hold_key(KEY_COMMA, false)

	button_named(launcher, "Chapter 17").grab_focus()
	await tap(JOY_BUTTON_A)
	await hold_key(KEY_PERIOD, true)
	deadline = Time.get_ticks_msec() + 4000
	while Time.get_ticks_msec() < deadline and not scan_failed(launcher):
		await tree.process_frame
	if not check(scan_failed(launcher), "fast-forward across a missing chapter shows the playback error"):
		return
	for _frame in 12:
		await tree.process_frame
		if not scan_failed(launcher) or scan.is_visible_in_tree():
			check(false, "holding fast-forward does not retry the failed scan")
			return
	await hold_key(KEY_PERIOD, false)
	if not check(scan_failed(launcher), "holding fast-forward does not retry the failed scan"):
		return
	if not await check_favorites(launcher, viewport):
		return

	if not await check_rankings(launcher, viewport):
		return
	if not await check_disk_usage(launcher, viewport):
		return
	if not await check_recent_artwork(launcher):
		return
	if not await check_quit_game(launcher, viewport):
		return
	if not await check_licence_controls(launcher):
		return
	await tap(JOY_BUTTON_B)
	await tap(JOY_BUTTON_B)
	button_named(launcher, "Arcadary service").grab_focus()
	await tap(JOY_BUTTON_A)
	await tap(JOY_BUTTON_B)
	button_named(launcher, "All-Time Best").pressed.emit()
	if not check(label_shown(launcher, "Turn on catalog lookup in Settings to see the rankings.")
			and not label_shown(launcher, "IN LIBRARY ONLY") and not label_shown(launcher, "SHOW ALL GAMES"),
			"rankings hide the X filter when catalog lookup is disabled"):
		return
	print("Playthrough launcher smoke passed.")
	tree.quit()


func check_library_controls(launcher: Node, viewport: Window) -> bool:
	var games := launcher.find_child("AllGames", true, false)
	var original_count := games.get_child_count()
	var picker := launcher.find_child("SystemPicker", true, false) as HBoxContainer
	if not check(best_choices(picker) == ["All systems", "7800", "NES"]
			and button_named(picker, "All systems").button_pressed,
			"the Library shows installed systems with compact labels"):
		return false
	var left := picker.get_child(0) as Control
	var right := picker.get_child(-1) as Control
	var edges := Vector2(left.global_position.x, right.global_position.x)
	if not check(label_shown(left, "LT") and label_shown(right, "RT"), "triggers flank the picker"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 0.0)
	if not check(button_named(picker, "NES").button_pressed and games.get_child_count() == original_count
			and games.is_ancestor_of(viewport.gui_get_focus_owner())
			and Vector2(left.global_position.x, right.global_position.x) == edges,
			"LT wraps to NES without moving the triggers or losing grid focus"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.8)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	if not check(button_named(picker, "All systems").button_pressed and games.get_child_count() == original_count,
			"holding RT advances only once and restores the full library"):
		return false
	await tap(JOY_BUTTON_DPAD_UP)
	if not check(picker.is_ancestor_of(viewport.gui_get_focus_owner()) and label_shown(launcher, "SELECT SYSTEM"),
			"D-pad up focuses the picker"):
		return false
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_A)
	if not check(button_named(picker, "7800").button_pressed
			and games.find_children("*", "Button", false, false).size() == 1, "A filters the grid to the one 7800 game"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 0.0)
	await tap(JOY_BUTTON_DPAD_DOWN)
	return check(games.is_ancestor_of(viewport.gui_get_focus_owner()), "D-pad down returns to the grid")


func check_favorites(launcher: Node, viewport: Window) -> bool:
	await tap(JOY_BUTTON_B)
	var tile := viewport.gui_get_focus_owner()
	if not check(is_instance_valid(tile), "B returns to the Library after Playthrough"):
		return false
	var tile_name := tile.name
	var library := button_named(launcher, "Library")
	var tab := button_named(launcher, "Favorites")
	var best := button_named(launcher, "All-Time Best")
	if not check(library.focus_mode == Control.FOCUS_NONE and tab.focus_mode == Control.FOCUS_NONE
			and best.focus_mode == Control.FOCUS_NONE, "none of the launcher tabs takes focus"):
		return false
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	if not check(tab.button_pressed and viewport.gui_get_focus_owner() == null,
			"R1 selects empty Favorites with no focused control"):
		return false
	await tap(JOY_BUTTON_DPAD_LEFT)
	await move_axis(JOY_AXIS_LEFT_X, 1.0)
	await move_axis(JOY_AXIS_LEFT_X, 0.0)
	if not check(tab.button_pressed and viewport.gui_get_focus_owner() == null,
			"directional input leaves empty Favorites selected without a focus highlight"):
		return false
	await tap(JOY_BUTTON_LEFT_SHOULDER)
	await tap(JOY_BUTTON_A)
	await tap(JOY_BUTTON_DPAD_RIGHT)
	var favorite := launcher.find_child("FavoriteGame", true, false) as Button
	if not check(is_instance_valid(favorite) and viewport.gui_get_focus_owner() == favorite,
			"D-pad right focuses Favorite on Game Info"):
		return false
	await tap(JOY_BUTTON_A)
	if not check(viewport.gui_get_focus_owner().accessibility_name == "Remove from Favorites", "A favorites the game"):
		return false
	await tap(JOY_BUTTON_B)
	tile = viewport.gui_get_focus_owner()
	if not check(is_instance_valid(tile) and tile.name == tile_name and tile.has_node("FavoriteStar"),
			"the Library restores the focused tile with its star"):
		return false
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	tile = viewport.gui_get_focus_owner()
	if not check(is_instance_valid(tile) and tile.name == tile_name and tile.has_node("FavoriteStar"),
			"Favorites shows the starred game"):
		return false
	await tap(JOY_BUTTON_Y)
	var deadline := Time.get_ticks_msec() + 4000
	while viewport.gui_get_focus_owner() != null and Time.get_ticks_msec() < deadline:
		await get_tree().process_frame
	return check(tab.button_pressed and viewport.gui_get_focus_owner() == null and label_shown(launcher, "ADD GAMES"),
			"Y removes the only favorite, leaving X for Add games")


func check_rankings(launcher: Node, viewport: Window) -> bool:
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	var best := button_named(launcher, "All-Time Best")
	if not check(is_instance_valid(best) and best.button_pressed, "R1 moves from Favorites to All-Time Best"):
		return false
	var first := viewport.gui_get_focus_owner() as Button
	var ranks := first.get_parent()
	var scroll := scroll_ancestor(first)
	var pool_limit := ceili(scroll.size.y / 54.0) + 7
	if not check(first.name == "Rank1" and ranks.get_child_count() <= pool_limit,
			"opening All-Time Best creates only a viewport of ranking buttons"):
		return false
	var picker := launcher.find_child("BestSystemPicker", true, false) as HBoxContainer
	var columns := launcher.find_child("BestColumns", true, false) as Control
	var heading_y := columns.global_position.y
	var counts := {"2600": 81, "NES": 142, "PS1": 147}
	var systems := ["All systems", "2600", "PS1"]
	if FileAccess.file_exists(OS.get_executable_path().get_base_dir().path_join("mesen_libretro.so")):
		systems.insert(2, "NES")
	if not check(best_choices(picker) == systems.slice(0, 3) and button_named(picker, "All systems").button_pressed,
			"the picker starts with All systems followed by installed cores"):
		return false
	var zelda := ranks.get_node("Rank5") as Button
	var genre := "Action-Adventure with Exploration and Puzzle Solving"
	var pokemon := ranks.get_node("Rank8") as Button
	var genre_deadline := Time.get_ticks_msec() + 4000
	while not label_shown(pokemon, "RPG") and Time.get_ticks_msec() < genre_deadline:
		await get_tree().process_frame
	if not check(label_shown(columns, "GENRE") and label_shown(first, "Puzzle")
			and label_shown(zelda, genre) and zelda.accessibility_description.contains(genre + " / Fantasy")
			and label_shown(pokemon, "RPG") and pokemon.accessibility_description.contains("Role-Playing / Turn-Based")
			and ranks.get_node("Rank3").find_child("Genre", true, false).text == "—",
			"ranked genres show the primary label or abbreviation and retain the full accessible genre"):
		return false
	var tetris := ["GB", "NES", "C64", "+10"]
	if not check(chip_texts(first) == tetris and chips_fit(first)
			and first.accessibility_description.contains("Elektronika 60"),
			"Tetris keeps three relevant systems and the remaining count on one line"):
		return false
	var original_size := viewport.content_scale_size
	var aspect := viewport.content_scale_aspect
	viewport.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_IGNORE
	viewport.content_scale_size = Vector2i(900, 720)
	for _frame in 4:
		await get_tree().process_frame
	if not check(chip_texts(first) == ["GB", "NES", "+11"] and chips_fit(first),
			"medium rankings keep two systems and update the remaining count"):
		return false
	viewport.content_scale_size = Vector2i(640, 720)
	for _frame in 4:
		await get_tree().process_frame
	if not check(zelda.accessibility_name == "The Legend of Zelda: Ocarina of Time" and zelda.size.y == 52
			and clipped_cell(zelda, zelda.accessibility_name) and clipped_cell(zelda, genre),
			"narrow rankings keep long titles and genres on one line with ellipses"):
		return false
	if not check(chip_texts(first) == ["GB", "+12"] and chips_fit(first)
			and viewport.get_visible_rect().encloses(first.find_child("Systems", true, false).get_global_rect()),
			"narrow Tetris keeps GB, the exact remaining count and fixed row height"):
		return false
	viewport.content_scale_aspect = aspect
	viewport.content_scale_size = original_size
	for _frame in 4:
		await get_tree().process_frame
	if not check(first.has_focus() and chip_texts(first) == tetris and chips_fit(first),
			"resizing restores the preferred chips without moving focus"):
		return false
	await tap(JOY_BUTTON_DPAD_UP)
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_A)
	if not check(button_named(picker, "2600").button_pressed
			and label_shown(launcher, "0 of %d in library" % counts["2600"]),
			"D-pad and A select the first installed system"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 0.0)
	if not check(viewport.gui_get_focus_owner().name == "Rank1" and scroll.scroll_vertical == 0,
			"LT returns to the first global rank without manual scrolling"):
		return false
	for _step in 20:
		await tap(JOY_BUTTON_DPAD_DOWN)
	if not check(viewport.gui_get_focus_owner().name == "Rank21" and scroll.scroll_vertical > 0
			and columns.global_position.y == heading_y and columns.get_global_rect().end.y <= scroll.global_position.y
			and ranks.get_child_count() <= pool_limit, "the D-pad crosses recycled windows under fixed headings"):
		return false
	await move_axis(JOY_AXIS_LEFT_Y, 1.0)
	var elapsed := 0.0
	var early_rank := 0
	while elapsed < 2.0:
		await get_tree().process_frame
		elapsed += get_process_delta_time()
		if early_rank == 0 and elapsed >= 1.0:
			early_rank = String(viewport.gui_get_focus_owner().name).trim_prefix("Rank").to_int()
	await move_axis(JOY_AXIS_LEFT_Y, 0.0)
	var late_rank := String(viewport.gui_get_focus_owner().name).trim_prefix("Rank").to_int()
	if not check(early_rank - 21 in range(7, 12) and late_rank - early_rank > early_rank - 21 + 4
			and ranks.get_child_count() <= pool_limit,
			"a sustained downward stick accelerates through rankings after the normal first second"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	if not check(button_named(picker, "2600").button_pressed and scroll.scroll_vertical == 0
			and viewport.gui_get_focus_owner().position.y == 0 and viewport.gui_get_focus_owner().get_parent() == ranks,
			"changing system deep in the rankings focuses the first matching row and scrolls to the top"):
		return false
	for _step in 15:
		await tap(JOY_BUTTON_DPAD_DOWN)
	if not check(scroll.scroll_vertical > 0, "the filtered ranking scrolls under the fixed header"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 0.0)
	if not check(scroll.scroll_vertical == 0 and viewport.gui_get_focus_owner().name == "Rank1",
			"returning to All systems from a scrolled system focuses rank one"):
		return false
	scroll.scroll_vertical = int(scroll.get_v_scroll_bar().max_value)
	for _frame in 3:
		await get_tree().process_frame
	var last := launcher.find_child("Rank1000", true, false) as Button
	if not check(is_instance_valid(last) and last.accessibility_name == "Sonic Spinball",
			"All-Time Best renders the final master rank offline"):
		return false
	if not check(is_equal_approx(last.size.x, ranks.size.x),
			"a ranking row bound after scrolling spans the list width"):
		return false
	last.grab_focus()
	await tap(JOY_BUTTON_DPAD_UP)
	if not check(viewport.gui_get_focus_owner().name == "Rank999", "last ranks support controller navigation"):
		return false
	await hold_key(KEY_UP, true)
	await hold_key(KEY_UP, false)
	var ranked := viewport.gui_get_focus_owner()
	while ranked.accessibility_name != "Double Dragon II: The Revenge" and ranked.name != "Rank1":
		await tap(JOY_BUTTON_DPAD_UP)
		ranked = viewport.gui_get_focus_owner()
	var fixture_rank := ranked.name
	if not check(ranked.accessibility_name == "Double Dragon II: The Revenge",
			"keyboard and controller reach the ranked library fixture"):
		return false
	var offset := scroll.scroll_vertical
	var grid_tile := launcher.find_child("AllGames", true, false).get_child(0)
	await tap(JOY_BUTTON_A)
	if not check(button_named(launcher, "Game Info") != null and label_shown(launcher, "Library Fixture 26"),
			"a recycled ranking row opens its bound game"):
		return false
	var detail_rank := launcher.find_child("DetailRankBadge", true, false) as PanelContainer
	if not check(detail_rank != null and detail_rank.is_visible_in_tree()
			and label_shown(detail_rank, "#" + String(fixture_rank).trim_prefix("Rank")),
			"the opened game shows its rank over the fallback poster"):
		return false
	var poster := detail_rank.get_parent().get_parent() as Control
	var badge_offset := detail_rank.global_position - poster.global_position
	if not check(badge_offset.x < 16 and badge_offset.y < 16,
			"the detail rank stays in the poster's upper-left corner"):
		return false
	await tap(JOY_BUTTON_B)
	for _frame in 3:
		await get_tree().process_frame
	if not check(viewport.gui_get_focus_owner() == ranked and ranked.name == fixture_rank and scroll.scroll_vertical == offset
			and is_instance_valid(grid_tile) and ranks.get_child_count() <= pool_limit,
			"Back retains the focused row, scroll offset and existing library grids"):
		return false
	if not check(label_shown(launcher, "1 of 1,000 in library"), "the counter covers every rank with All systems"):
		return false
	if not check(chip_texts(ranked) == ["NES"] and chips_fit(ranked)
			and ranked.accessibility_description.contains("NES (in library)"),
			"a recycled one-system row shows just its owned NES chip"):
		return false
	for index in range(1, systems.size()):
		await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
		await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
		var system: String = systems[index]
		var focused := viewport.gui_get_focus_owner()
		if not check(button_named(picker, system).button_pressed and String(focused.name).begins_with("Rank")
				and scroll.scroll_vertical == 0 and focused.position.y == 0
				and focused.accessibility_description.contains("PlayStation" if system == "PS1" else system), "RT filters and focuses " + system):
			return false
		var count_text := "%d of %d in library" % [int(system == "NES"), counts[system]]
		if not check(label_shown(launcher, count_text), count_text):
			return false
		if system == "PS1":
			await tap(JOY_BUTTON_X)
			if not check(picker.is_ancestor_of(viewport.gui_get_focus_owner()) and label_shown(launcher, "No ranked PlayStation games in your library yet."),
					"owned-only PlayStation keeps the picker usable on an empty list"):
				return false
			await tap(JOY_BUTTON_X)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 0.0)
	if not check(button_named(picker, "PS1").button_pressed, "LT wraps to the final system"):
		return false
	if not check(DirAccess.remove_absolute(OS.get_environment("ARCADARY_SWANSTATION")) == OK,
			"the installed PlayStation fixture can be removed"):
		return false
	await tap(JOY_BUTTON_LEFT_SHOULDER)
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	if not check(best_choices(picker) == systems.slice(0, -1) and button_named(picker, "All systems").button_pressed
			and label_shown(launcher, "1 of 1,000 in library"),
			"returning to rankings falls back to All systems when the selected core was removed"):
		return false
	await tap(JOY_BUTTON_X)
	if not check(viewport.gui_get_focus_owner().name == fixture_rank, "owned-only keeps the ranked game focused"):
		return false
	await tap(JOY_BUTTON_Y)
	var deadline := Time.get_ticks_msec() + 4000
	while Time.get_ticks_msec() < deadline:
		var starred := viewport.gui_get_focus_owner()
		if starred != null and starred.name == fixture_rank and starred.find_child("FavoriteStar", true, false).is_visible_in_tree():
			break
		await get_tree().process_frame
	if not check(Time.get_ticks_msec() < deadline, "Y marks the owned row without changing its global rank"):
		return false
	await tap(JOY_BUTTON_A)
	(launcher.find_child("ManageGame", true, false) as Button).pressed.emit()
	button_named(launcher, "Remove from library").pressed.emit()
	var confirm := launcher.find_child("RemoveGame", true, false)
	button_named(confirm, "Remove").pressed.emit()
	await wait_for_library()
	for _frame in 3:
		await get_tree().process_frame
	if not check(label_shown(launcher, "0 of 1,000 in library") and picker.is_ancestor_of(viewport.gui_get_focus_owner())
			and launcher.find_child(fixture_rank, true, false) == null,
			"removing a game from details updates the owned-only ranking"):
		return false
	await tap(JOY_BUTTON_B)
	return true


func best_choices(picker: Control) -> Array:
	return picker.find_children("*", "Button", false, false).filter(func(pill): return pill.visible).map(
			func(pill): return pill.text)


func clipped_cell(row: Control, text: String) -> bool:
	for label: Label in row.find_children("*", "Label", true, false):
		if label.text == text:
			var width := label.get_theme_font("font").get_string_size(text, HORIZONTAL_ALIGNMENT_LEFT, -1,
					label.get_theme_font_size("font_size")).x
			return (label.size.x < width and label.get_line_count() == 1
					and label.text_overrun_behavior == TextServer.OVERRUN_TRIM_ELLIPSIS
					and row.get_global_rect().encloses(label.get_global_rect()))
	return false


func chip_texts(row: Control) -> Array:
	return row.find_child("Systems", true, false).get_children().map(func(chip): return chip.text)


func chips_fit(row: Control) -> bool:
	var cell := row.find_child("Systems", true, false) as Control
	var right := 0.0
	for chip: Label in cell.get_children():
		if chip.position.y != 0 or chip.position.x < right or not cell.get_global_rect().encloses(chip.get_global_rect()):
			return false
		right = chip.position.x + chip.size.x
	return row.size.y == 52 and row.get_global_rect().encloses(cell.get_global_rect())


func check_disk_usage(launcher: Node, viewport: Window) -> bool:
	await tap(JOY_BUTTON_START)
	if not check(button_named(launcher, "Compress game files") == null, "Settings has no compression toggle"):
		return false
	button_named(launcher, "Disk usage").grab_focus()
	await tap(JOY_BUTTON_A)
	var toggle := button_named(launcher, "Auto-compress ROMs")
	var bulk := button_named(launcher, "Compress existing games")
	if not check(toggle != null and toggle.toggle_mode, "Disk usage shows an automatic compression toggle"):
		return false
	if not toggle.disabled:
		if not check(bulk != null and bulk.global_position.y >= toggle.get_global_rect().end.y
				and not toggle.button_pressed and label_shown(launcher, toggle.accessibility_description),
				"the bulk action sits below the off-by-default switch and controller focus shows help"):
			return false
		await tap(JOY_BUTTON_DPAD_DOWN)
		var hover := InputEventMouseMotion.new()
		hover.position = toggle.get_global_rect().get_center()
		viewport.push_input(hover, true)
		await get_tree().process_frame
		if not check(not toggle.has_focus() and label_shown(launcher, toggle.accessibility_description),
				"hovering shows automatic compression help without moving controller focus"):
			return false
		await tap(JOY_BUTTON_DPAD_RIGHT)
		await tap(JOY_BUTTON_DPAD_DOWN)
		var row := viewport.gui_get_focus_owner()
		if not check(row != toggle and label_shown(launcher, row.accessibility_name)
				and not label_shown(launcher, toggle.accessibility_description),
				"controller focus shows the row's help with the pointer still over the switch"):
			return false
		await tap(JOY_BUTTON_DPAD_RIGHT)
		await tap(JOY_BUTTON_A)
		await tap(JOY_BUTTON_B)
		await tap(JOY_BUTTON_A)
		if not check(toggle.has_focus() and toggle.button_pressed, "the D-pad can reach the switch and A saves the setting"):
			return false
		await tap(JOY_BUTTON_A)
		await tap(JOY_BUTTON_Y)
		var deadline := Time.get_ticks_msec() + 3000
		while bulk.disabled and Time.get_ticks_msec() < deadline:
			await get_tree().process_frame
		if not check(label_with(launcher, "Saved about ", ".") and not toggle.button_pressed,
				"Y compresses existing games independently of the automatic setting"):
			return false
	await tap(JOY_BUTTON_B)
	await tap(JOY_BUTTON_B)
	return true


func check_recent_artwork(launcher: Node) -> bool:
	button_named(launcher, "Library").pressed.emit()
	await get_tree().process_frame
	var grid := launcher.find_child("AllGames", true, false)
	var recent := launcher.find_child("RecentGames", true, false)
	var data := fixture_data()
	var played := data.path_join("played")
	var media := data.path_join("cache/media")
	DirAccess.make_dir_recursive_absolute(played)
	DirAccess.make_dir_recursive_absolute(media)
	var tiles: Array[StringName] = []
	var history: Array[String] = []
	var landscape_path := ""
	for fixture: String in ["library-smoke-24", "library-smoke-25"]:
		var tile_name: String = "Game_Catalog_" + fixture.to_utf8_buffer().hex_encode().to_upper()
		var document := FileAccess.get_file_as_string(fixture_document(tile_name)).split("\n", true, 1)
		var game: Dictionary = JSON.parse_string(document[1])
		var sha1: String = game.releases[0].files[0].sha1
		tiles.append(tile_name)
		history.append(played.path_join(sha1))
		FileAccess.open(history.back(), FileAccess.WRITE).close()
		for picture in game.pictures:
			var width: int = {"landscape": 36, "poster": 12, "title": 24}[picture.kind]
			var image := Image.create_empty(width, 18, false, Image.FORMAT_RGBA8)
			image.fill(Color.ROYAL_BLUE if picture.kind == "landscape" else Color.ORANGE)
			var path := media.path_join(picture.url.sha256_text() + ".png")
			image.save_png(path)
			if picture.kind == "landscape":
				landscape_path = path
		await get_tree().create_timer(0.05).timeout
	await refresh_recent_shelf(grid)
	await wait_for_artwork(recent, tiles)
	var lead := recent.get_child(0) as Button
	var portrait := recent.get_node(NodePath(tiles[0])) as Button
	var grid_portrait := grid.get_node(NodePath(tiles[0])) as Button
	var grid_lead := grid.get_node(NodePath(tiles[1])) as Button
	if not check(lead.is_visible_in_tree() and lead.name == tiles[1] and tile_texture_size(lead) == Vector2(36, 18)
			and tile_texture_size(portrait) == Vector2(12, 18)
			and tile_texture_size(grid_lead) == Vector2.ZERO,
			"Recently Played loads landscape and poster without decoding the distant grid row"):
		return false
	if not check(absf(portrait.size.x - portrait.size.y * grid_portrait.size.x / grid_portrait.size.y) <= 1.0,
			"Recently Played and All Games use matching portrait proportions"):
		return false
	if "--smoke-headless" not in OS.get_cmdline_user_args():
		lead.grab_focus()
		for _frame in 3:
			await get_tree().process_frame
		await RenderingServer.frame_post_draw
		lead = recent.get_child(0)
		portrait = recent.get_node(NodePath(tiles[0]))
		var viewport := lead.get_viewport()
		var image := viewport.get_texture().get_image()
		var scale := Vector2(image.get_size()) / viewport.get_visible_rect().size
		var lead_color := image.get_pixelv(Vector2i(lead.get_global_rect().get_center() * scale))
		var portrait_color := image.get_pixelv(Vector2i(portrait.get_global_rect().get_center() * scale))
		if not check(lead_color.b > lead_color.r and portrait_color.r > portrait_color.b,
				"the lead landscape and adjacent poster both render"):
			return false
	grid_lead.grab_focus()
	await wait_for_artwork(grid, tiles)
	if not check(tile_texture_size(grid_lead) == Vector2(12, 18), "scrolling to the grid loads the poster"):
		return false
	lead.grab_focus()
	for _frame in 5:
		await get_tree().process_frame
	if not check(tile_texture_size(grid_lead) == Vector2.ZERO, "scrolling away releases distant posters"):
		return false
	if not await check_pairing_overlay(launcher, lead):
		return false
	var picker := launcher.find_child("SystemPicker", true, false)
	await tap(JOY_BUTTON_DPAD_DOWN)
	if not check(grid.is_ancestor_of(launcher.get_viewport().gui_get_focus_owner()),
			"Down from Recently Played goes straight to the grid"):
		return false
	await tap(JOY_BUTTON_DPAD_UP)
	if not check(picker.is_ancestor_of(launcher.get_viewport().gui_get_focus_owner()) and label_shown(launcher, "SELECT SYSTEM"),
			"Up from the first row reaches the system picker even with a carousel"):
		return false
	await tap(JOY_BUTTON_DPAD_UP)
	if not check(lead.has_focus(), "Up from the system picker returns to the carousel"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_LEFT, 0.0)
	if not check(lead.has_focus() and button_named(picker, "NES").button_pressed,
			"LT cycles systems without moving carousel focus"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	var poster := tile_texture(portrait)
	for name in [tiles[0], tiles[1]]:
		await tap(JOY_BUTTON_DPAD_RIGHT)
		var centered := launcher.get_viewport().gui_get_focus_owner()
		if not check(is_instance_valid(centered) and centered.name == name and centered.get_meta("featured", false),
				"right on the carousel centers the next game and wraps"):
			return false
		if not check(tile_texture(recent.get_node(NodePath(tiles[0]))) == poster,
				"the same poster stays visible while stepping through the carousel"):
			return false
	DirAccess.remove_absolute(landscape_path)
	await refresh_recent_shelf(grid)
	await wait_for_artwork(recent, tiles)
	lead = recent.get_child(0)
	if not check(lead.name == tiles[1] and tile_texture_size(lead) == Vector2(12, 18),
			"an uncached landscape falls back to the poster while offline"):
		return false
	if not await check_info_backdrop(grid, tiles[1], Vector2(12, 18), true, "offline landscape"):
		return false
	if not await check_info_backdrop(grid, tiles[0], Vector2(12, 18), true, "absent landscape"):
		return false
	# A larger cached landscape gives the small poster and title screenshot time to
	# decode first. No fallback should flash while the landscape is still pending.
	var wide := Image.create_empty(2048, 1024, false, Image.FORMAT_RGBA8)
	wide.fill(Color.ROYAL_BLUE)
	wide.save_png(landscape_path)
	if not await check_info_backdrop(grid, tiles[1], Vector2(1280, 640), false, "cached landscape"):
		return false
	DirAccess.remove_absolute(landscape_path)
	DirAccess.remove_absolute(history[1])
	await refresh_recent_shelf(grid)
	await wait_for_artwork(recent, [tiles[0]])
	lead = recent.get_child(0)
	return check(lead.name == tiles[0] and tile_texture_size(lead) == Vector2(12, 18),
			"a featured game without landscape art falls back to its poster")


func check_pairing_overlay(launcher: Node, lead: Button) -> bool:
	# Show the actual prompt over a focused landscape without opening a network listener.
	var prompt := launcher.find_child("PairingPrompt", true, false) as ColorRect
	var viewport := lead.get_viewport()
	if not check(lead.has_focus() and lead.get_meta("featured", false), "the carousel is highlighted before pairing"):
		return false
	prompt.ShowRequest("http://console.test:8080", "123   456")
	await get_tree().process_frame
	var layer := prompt.get_canvas_layer_node()
	if not check(layer != null and layer.layer > 0 and prompt.get_global_rect() == viewport.get_visible_rect()
			and label_shown(prompt, "123   456") and viewport.gui_get_focus_owner() == null,
			"the pairing code and full-screen backdrop occupy a layer above the library"):
		return false
	if "--smoke-headless" not in OS.get_cmdline_user_args():
		await RenderingServer.frame_post_draw
		var image := viewport.get_texture().get_image()
		var scale := Vector2(image.get_size()) / viewport.get_visible_rect().size
		var cover := lead.get_global_rect()
		var dimmed := image.get_pixelv(Vector2i((cover.position + Vector2(32, 32)) * scale))
		var panel := image.get_pixelv(Vector2i(cover.get_center() * scale))
		if not check(dimmed.b < 0.6 and absf(panel.b - panel.r) < 0.15,
				"the pairing backdrop dims the blue landscape and its dialog covers the center"):
			return false
	await tap(JOY_BUTTON_B)
	return check(not prompt.visible and lead.has_focus(), "B dismisses pairing and restores the carousel")


func seed_gallery_artwork() -> void:
	var media := fixture_data().path_join("cache/media")
	DirAccess.make_dir_recursive_absolute(media)
	var image := Image.create_empty(24, 18, false, Image.FORMAT_RGBA8)
	image.fill(Color.ORANGE)
	var url := "https://media.arcadary.org/playthrough/fixture/nes-gameplay.png"
	image.save_png(media.path_join(url.sha256_text() + ".png"))


func check_gallery_systems(launcher: Node, viewport: Window) -> bool:
	var system := launcher.find_child("ScreenshotSystem", true, false) as Label
	var strip := launcher.find_child("PictureStrip", true, false)
	await tap(JOY_BUTTON_DPAD_DOWN)
	if not check(system != null and system.text == "NES" and strip.find_child("Screenshot2", true, false) != null,
			"the screenshot gallery starts on the default system with both NES screenshots"):
		return false
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.6)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	var first := strip.find_child("Screenshot1", true, false)
	if not check(system.text == "Atari 7800" and strip.find_child("Screenshot2", true, false) == null
			and first == viewport.gui_get_focus_owner(),
			"one trigger press switches galleries once and restores focus on the new strip"):
		return false
	await tap(JOY_BUTTON_A)
	var viewer := launcher.find_child("ScreenshotViewer", true, false) as Control
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 1.0)
	await move_axis(JOY_AXIS_TRIGGER_RIGHT, 0.0)
	if not check(viewer.visible and label_shown(viewer, "NES") and label_shown(viewer, "1 / 2"),
			"switching in the full-screen viewer wraps past an uninstalled system and starts on its first screenshot"):
		return false
	await tap(JOY_BUTTON_DPAD_RIGHT)
	var photo := viewer.find_child("ScreenshotImage", true, false) as TextureRect
	var deadline := Time.get_ticks_msec() + 2000
	while photo.texture == null and Time.get_ticks_msec() < deadline:
		await get_tree().process_frame
	if not check(label_shown(viewer, "2 / 2")
			and photo.texture != null and photo.texture.get_size() == Vector2(24, 18),
			"the viewer loads and displays the selected system's gameplay screenshot"):
		return false
	await tap(JOY_BUTTON_B)
	return check(not viewer.visible and system.text == "NES"
			and strip.find_child("Screenshot1", true, false) == viewport.gui_get_focus_owner(),
			"closing the viewer keeps the selected gallery and restores focus")


func check_info_backdrop(grid: Node, tile: StringName, expected: Vector2, soft: bool, scenario: String) -> bool:
	var button := grid.get_node(NodePath(tile)) as Button
	button.grab_focus()
	button.pressed.emit()
	var launcher := get_tree().current_scene
	var loading := launcher.find_child("DetailBackdrop", true, false) as TextureRect
	if not soft and not check(loading != null and loading.texture == null, "Game info starts dark while loading the landscape"):
		return false
	var deadline := Time.get_ticks_msec() + 3000
	while Time.get_ticks_msec() < deadline:
		var backdrop := launcher.find_child("DetailBackdrop", true, false) as TextureRect
		if backdrop != null and backdrop.texture != null:
			var shader := backdrop.material as ShaderMaterial
			if not check(backdrop.texture.get_size() == expected and shader.get_shader_parameter("soft") == soft
					and label_shown(launcher, "Screenshots"),
					"Game info shows the correct first texture and softening for " + scenario):
				return false
			await return_to_updated_grid(grid)
			return true
		await get_tree().process_frame
	return check(false, "Game info loaded art for " + scenario)


func wait_for_artwork(shelf: Node, tiles: Array[StringName]) -> void:
	var deadline := Time.get_ticks_msec() + 3000
	while Time.get_ticks_msec() < deadline:
		var ready := true
		for tile in tiles:
			var button := shelf.get_node_or_null(NodePath(tile)) as Button
			if not button or tile_texture_size(button) == Vector2.ZERO:
				ready = false
		if ready:
			return
		await get_tree().process_frame


func refresh_recent_shelf(grid: Node) -> void:
	(grid.get_child(0) as Button).grab_focus()
	await tap(JOY_BUTTON_A)
	await return_to_updated_grid(grid)


func return_to_updated_grid(grid: Node) -> void:
	var previous := grid.get_child(0)
	await tap(JOY_BUTTON_B)
	var deadline := Time.get_ticks_msec() + 4000
	while is_instance_valid(previous) and Time.get_ticks_msec() < deadline:
		await get_tree().process_frame
	for _frame in 3:
		await get_tree().process_frame


func tile_texture(tile: Button) -> Texture2D:
	for child in tile.get_children():
		if child is TextureRect and not child.show_behind_parent and child.texture != null:
			return child.texture
	return null


func tile_texture_size(tile: Button) -> Vector2:
	var texture := tile_texture(tile)
	return texture.get_size() if texture else Vector2.ZERO


func check_manage_release(launcher: Node, viewport: Window) -> bool:
	var game := button_named(launcher, "Manage Release Fixture")
	if not check(game != null, "the two Amiga releases are grouped as one game"):
		return false
	if not check(game.accessibility_description == "Verified copy.", "a library tile on another computer has no device result"):
		return false
	game.grab_focus()
	await tap(JOY_BUTTON_A)
	if not check(button_named(launcher, "Game Info") != null and launcher.find_child("DeviceVerdict", true, false) == null,
			"Game info on another computer has no device verdict"):
		return false
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	var first := button_named(launcher, "Europe")
	var second := button_named(launcher, "USA")
	if not check(first != null and second != null, "both releases are installed"):
		return false
	if not check(first.size.y == 53 and not first.accessibility_description.contains("Steam")
			and not first.accessibility_description.contains("flickers")
			and not second.accessibility_description.contains("Untested"),
			"releases on another computer have no device result or reason"):
		return false
	first.grab_focus()
	await tap(JOY_BUTTON_Y)
	first = viewport.gui_get_focus_owner() as Button
	await tap(JOY_BUTTON_DPAD_RIGHT)
	var menu := launcher.find_child("ManagePopup", true, false) as Control
	if not check(menu.is_visible_in_tree() and viewport.gui_get_focus_owner() == button_named(menu, "Manage disks")
			and button_named(menu, "Remove release") != null, "Right opens the release menu with both Amiga actions"):
		return false
	await tap(JOY_BUTTON_A)
	var disks := launcher.find_child("ManageDisks", true, false) as Control
	if not check(disks.is_visible_in_tree() and not menu.is_visible_in_tree(), "A opens the disk manager from the menu"):
		return false
	await tap(JOY_BUTTON_B)
	if not check(viewport.gui_get_focus_owner() == first, "Back from the disk manager restores the release row"):
		return false
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_DPAD_DOWN)
	await tap(JOY_BUTTON_A)
	var confirm := launcher.find_child("RemoveGame", true, false) as Control
	if not check(confirm.is_visible_in_tree() and viewport.gui_get_focus_owner() == button_named(confirm, "Cancel")
			and label_shown(confirm, "Amiga · Europe")
			and label_shown(confirm, "This deletes files used only by this release. Your saved progress and files used by other releases will be kept."),
			"confirmation identifies the release, explains what is kept, and focuses Cancel"):
		return false
	await tap(JOY_BUTTON_A)
	if not check(not confirm.is_visible_in_tree() and viewport.gui_get_focus_owner() == first
			and default_marker_on(first), "Cancel restores the same installed release and default"):
		return false
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_DPAD_DOWN)
	await tap(JOY_BUTTON_A)
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_A)
	var remaining := viewport.gui_get_focus_owner() as Button
	if not check(not confirm.is_visible_in_tree() and button_named(launcher, "Europe") == null
			and remaining != null and remaining == button_named(launcher, "USA") and default_marker_on(remaining)
			and label_shown(remaining.get_parent(), "2/2 disks"),
			"removing the default focuses the remaining launch release and keeps its shared disk installed"):
		return false
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_A)
	if not check(disks.is_visible_in_tree() and label_shown(disks, "Shared data.adf · Shared disk"),
			"the disk manager identifies the retained shared disk"):
		return false
	await tap(JOY_BUTTON_B)
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_DPAD_DOWN)
	await tap(JOY_BUTTON_A)
	await tap(JOY_BUTTON_DPAD_RIGHT)
	await tap(JOY_BUTTON_A)
	await wait_for_library()
	return check(button_named(launcher, "Game Info") == null and button_named(launcher, "Manage Release Fixture") == null
			and viewport.gui_get_focus_owner() != null, "removing the last release returns focus to the refreshed library")


func check_c64_controls(launcher: Node) -> bool:
	var guided := button_named(launcher, "C64 with a guide")
	if not check(guided != null, "the synthetic C64 release appears in the library"):
		return false
	guided.grab_focus()
	await tap(JOY_BUTTON_A)
	var controls := button_named(launcher, "Controls")
	if not check(controls != null, "a published C64 Start action enables Controls"):
		return false
	controls.grab_focus()
	await tap(JOY_BUTTON_A)
	var guide := launcher.find_child("GameControlsScreen", true, false)
	# Exercise the gamepad layout even when the smoke runner has no physical pad.
	const GENERIC_GAMEPAD := 1  # NesControlsScreen.Pad.Generic
	guide.call("BuildLayout", GENERIC_GAMEPAD)
	var start := button_named(guide, "Start · Start the game")
	var select := button_named(guide, "Back · Pause or resume")
	if not check(start != null and select != null and not label_shown(guide, "Fire") and not label_shown(guide, "Joystick"),
			"the C64 gamepad guide shows published Start and Select actions without generic rows"):
		return false
	if not check(button_named(guide, "West · Launch Force") != null and button_named(guide, "North · Skip trainer") != null,
			"the C64 gamepad guide shows the buttons a release maps"):
		return false
	await tap(JOY_BUTTON_B)
	await tap(JOY_BUTTON_B)
	var unguided := button_named(launcher, "C64 without a guide")
	if not check(unguided != null, "the C64 release with no published guide appears in the library"):
		return false
	unguided.grab_focus()
	await tap(JOY_BUTTON_A)
	return check(button_named(launcher, "Game Info") != null and button_named(launcher, "Controls") == null,
		"a C64 release without published actions has no Controls button")


func check_quit_game(launcher: Node, viewport: Window) -> bool:
	var grid := launcher.find_child("AllGames", true, false)
	var tile := button_named(grid, "A Incompatible Fixture")
	tile.grab_focus()
	await tap(JOY_BUTTON_A)
	var controls := button_named(launcher, "Controls")
	if not check(controls != null, "Game Info offers Controls for the default release with a published guide"):
		return false
	controls.grab_focus()
	await tap(JOY_BUTTON_A)
	var guide := launcher.find_child("GameControlsScreen", true, false)
	if not check(label_shown(guide, "Jump over hazards") and label_shown(guide, "Hold for a higher jump.")
			and not label_shown(guide, "Not used"), "Controls shows the release action and its detail"):
		return false
	await tap(JOY_BUTTON_B)
	var play := launcher.find_child("PlayGame", true, false) as Button
	play.grab_focus()
	var prompt := launcher.find_child("PairingPrompt", true, false) as ColorRect
	prompt.ShowRequest("http://console.test:8080", "123   456")
	if not check(prompt.visible, "pairing is visible before a pending launch completes"):
		return false
	# Simulate a launch completing independently of controller input.
	play.pressed.emit()
	await get_tree().process_frame
	if not check(not prompt.visible and not play.is_visible_in_tree(), "playback dismisses pairing before taking input"):
		return false
	await tap(JOY_BUTTON_START)
	if not check(button_named(launcher, "Resume") == null, "tapping Start stays in the game"):
		return false
	var start := InputEventJoypadButton.new()
	start.button_index = JOY_BUTTON_START
	start.pressed = true
	Input.parse_input_event(start)
	await get_tree().create_timer(1.1).timeout
	start.pressed = false
	Input.parse_input_event(start)
	await get_tree().process_frame
	var quit := button_named(launcher, "Quit game")
	if not check(quit != null and button_named(launcher, "Save") != null, "holding Start opens Save and Quit game"):
		return false
	controls = button_named(launcher, "Controls")
	if not check(controls != null, "the pause menu offers Controls for the running release"):
		return false
	controls.grab_focus()
	await tap(JOY_BUTTON_A)
	if not check(label_shown(launcher, "Jump over hazards"), "the in-game guide shows the running release's action"):
		return false
	await tap(JOY_BUTTON_B)
	button_named(launcher, "Save").grab_focus()
	await tap(JOY_BUTTON_A)
	if not check(label_shown(launcher, "Saved"), "the menu saves the session before quitting"):
		return false
	quit.grab_focus()
	await tap(JOY_BUTTON_A)
	if not check(viewport.gui_get_focus_owner().name == "PlayGame", "Quit game restores Play on Game Info"):
		return false
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	await tap(JOY_BUTTON_DPAD_UP)
	if not check(viewport.gui_get_focus_owner().accessibility_name == "USA", "a non-default release can launch independently"):
		return false
	await tap(JOY_BUTTON_A)
	await hold_key(KEY_ESCAPE, true)
	await hold_key(KEY_ESCAPE, false)
	if not check(button_named(launcher, "Controls") == null,
			"the non-default release does not inherit the default release's controls"):
		return false
	button_named(launcher, "Quit game").grab_focus()
	await tap(JOY_BUTTON_A)
	var row := viewport.gui_get_focus_owner()
	if not check(row.accessibility_name == "USA" and row.accessibility_description.contains("Today")
			and not default_marker_on(row) and default_marker_on(button_named(launcher, "Europe")),
			"Quit game restores the selected release and updates play history while keeping the default"):
		return false
	await return_to_updated_grid(grid)
	return check(viewport.gui_get_focus_owner().text == "A Incompatible Fixture", "Back returns to the original library tile")


func check_licence_controls(launcher: Node) -> bool:
	await tap(JOY_BUTTON_START)
	button_named(launcher, "Licences").grab_focus()
	await tap(JOY_BUTTON_A)
	await tap(JOY_BUTTON_A)
	var scroll: ScrollContainer
	for node in launcher.find_children("*", "ScrollContainer", true, false):
		if node.is_visible_in_tree() and node.get_v_scroll_bar().visible:
			scroll = node
			break
	if not check(scroll != null and label_shown(launcher, "Arcadary"), "Settings opens the licence text"):
		return false
	await tap(JOY_BUTTON_DPAD_DOWN)
	var offset := scroll.scroll_vertical
	if not check(offset > 0, "D-pad down scrolls the licence text"):
		return false
	for bumper in [JOY_BUTTON_LEFT_SHOULDER, JOY_BUTTON_RIGHT_SHOULDER]:
		await tap(bumper)
		if not check(scroll.scroll_vertical == offset, "a bumper leaves the licence scroll position alone"):
			return false
	await hold_key(KEY_PAGEDOWN, true)
	await hold_key(KEY_PAGEDOWN, false)
	return check(scroll.scroll_vertical > offset, "Page Down still pages licence text")


func scan_failed(launcher: Node) -> bool:
	return label_shown(launcher, "Not available offline") or label_shown(launcher, "Chapter unavailable")


func check_game_info(launcher: Node) -> bool:
	await get_tree().process_frame
	await get_tree().process_frame
	var chips := launcher.find_child("GameSystems", true, false)
	if not check(chips != null and label_shown(chips.get_child(0), "NES") and label_shown(chips, "+1"),
			"Game info shows the installed system first and counts distinct other systems"):
		return false
	var verdict := chips.find_child("DeviceVerdict", true, false) as Control
	if not check(verdict != null and verdict.is_visible_in_tree() and verdict.tooltip_text == "Works on Steam Deck",
			"Game info keeps a positive device verdict visible"):
		return false
	var play := launcher.find_child("PlayGame", true, false) as Button
	var favorite := launcher.find_child("FavoriteGame", true, false) as Button
	if not check(play != null and play.has_focus() and favorite != null
			and favorite.global_position.x > play.get_global_rect().end.x + 200,
			"Play takes focus with secondary actions grouped separately"):
		return false
	await move_axis(JOY_AXIS_LEFT_X, 0.9)
	if not check(favorite.has_focus(), "left stick moves from Play to the first icon"):
		return false
	var prompt := launcher.find_child("PairingPrompt", true, false) as ColorRect
	prompt.ShowRequest("http://console.test:8080", "123   456")
	await tap(JOY_BUTTON_RIGHT_SHOULDER)
	if not check(label_shown(prompt, "123   456") and favorite.is_visible_in_tree()
			and launcher.get_viewport().gui_get_focus_owner() == null,
			"the pairing prompt covers Game Info and blocks tab navigation"):
		return false
	await tap(JOY_BUTTON_B)
	if not check(not prompt.visible and favorite.has_focus(), "B closes pairing and restores the Game Info action"):
		return false
	await move_axis(JOY_AXIS_LEFT_X, 1.0)
	if not check(favorite.has_focus(), "a held stick does not skip icons"):
		return false
	await move_axis(JOY_AXIS_LEFT_X, 0.0)
	await move_axis(JOY_AXIS_LEFT_X, -0.9)
	await move_axis(JOY_AXIS_LEFT_X, 0.0)
	if not check(play.has_focus(), "left stick can return to Play"):
		return false
	var poster := launcher.find_child("DetailPoster", true, false) as Control
	var why := launcher.find_child("GameImpact", true, false) as RichTextLabel
	return check(poster != null and why != null and why.global_position.y > poster.get_global_rect().end.y
			and label_shown(launcher, "About the sample.") and label_shown(launcher, "Why it matters")
			and why.get_parsed_text() == "Literal [b]text[/b]. Context.",
			"Game info groups impact and significance below the poster and keeps catalog text literal")


func default_marker_on(row: Button) -> bool:
	var markers := scroll_ancestor(row).find_children("DefaultRelease", "TextureRect", true, false)
	return (markers.size() == 1 and markers[0].is_visible_in_tree() and row.get_parent().is_ancestor_of(markers[0])
			and markers[0].get_global_rect().end.x < row.get_parent().find_child("ReleaseName", true, false).global_position.x)


func check_release_names(launcher: Node, viewport: Window, selected: Button) -> bool:
	var original_size := viewport.content_scale_size
	var aspect := viewport.content_scale_aspect
	viewport.content_scale_aspect = Window.CONTENT_SCALE_ASPECT_IGNORE
	viewport.content_scale_size = Vector2i(960, 720)
	for _frame in 4:
		await get_tree().process_frame
	var rows := scroll_ancestor(selected)
	var footer := launcher.find_child("ReleaseLegend", true, false) as Control
	if not check(rows.get_global_rect().end.x <= 960 and footer.get_parent_control().get_global_rect().end.x <= 960,
			"the release footer wraps instead of widening a narrow page"):
		return false
	var heading := rows.find_child("ReleaseHeading", true, false).find_child("ReleaseName", true, false) as Label
	var plain := button_named(launcher, "USA")
	var first := plain.get_parent().find_child("ReleaseName", true, false) as Label
	if not check(first.global_position.x == heading.global_position.x and first.global_position.x ==
			selected.get_parent().find_child("ReleaseName", true, false).global_position.x,
			"the column header, default and focused release names line up"):
		return false
	if not check(first.get_parent().get_child_count() == 1
			and absf(first.get_global_rect().get_center().y - plain.get_global_rect().get_center().y) <= 1.0,
			"a release name with no subtitle is vertically centered"):
		return false
	for color in ["Red", "Blue"]:
		var subtitle := "%s Version · Super Game Boy Enhanced" % color
		var title := "USA, Europe · " + subtitle
		var copy := button_named(launcher, title)
		var name := copy.get_parent().find_child("ReleaseName", true, false) as Label if copy != null else null
		var detail := name.get_parent().get_child(1) as Label if name != null and name.get_parent().get_child_count() == 2 else null
		if not check(copy != null and copy.accessibility_name == "NES · " + title and copy.size.y == 53
				and copy.tooltip_text == title and name != null and name.text == "USA, Europe"
				and detail != null and detail.text == subtitle and detail.global_position.y >= name.get_global_rect().end.y
				and clipped_cell(copy.get_parent(), subtitle) and name.global_position.x == first.global_position.x,
				"narrow releases show the %s subtitle below the region and retain the full name in tooltips and accessibility" % color):
			return false
	viewport.content_scale_size = original_size
	viewport.content_scale_aspect = aspect
	for _frame in 4:
		await get_tree().process_frame
	return true


func release_legend(launcher: Node, footage: bool, replay: bool) -> bool:
	var legend := launcher.find_child("ReleaseLegend", true, false)
	var icons := legend.find_children("*", "TextureRect", true, false).filter(func(icon): return icon.is_visible_in_tree())
	return (icons.size() == 1 + int(footage) + int(replay)
			and label_shown(legend, "Default")
			and label_shown(legend, "Recorded here") == footage and label_shown(legend, "Play from here") == replay)


func label_shown(launcher: Node, text: String) -> bool:
	for node in launcher.find_children("*", "Label", true, false):
		var label := node as Label
		if label.is_visible_in_tree() and label.text == text:
			return true
	return false


func label_with(launcher: Node, prefix: String, suffix: String) -> bool:
	for node in launcher.find_children("*", "Label", true, false):
		var label := node as Label
		if label.is_visible_in_tree() and label.text.begins_with(prefix) and label.text.ends_with(suffix):
			return true
	return false


func button_named(launcher: Node, title: String) -> Button:
	for node in launcher.find_children("*", "Button", true, false):
		var button := node as Button
		# Chapter rows carry their title as the accessibility name.
		if button.is_visible_in_tree() and (button.text.contains(title) or button.accessibility_name.contains(title)):
			return button
	return null


func scroll_ancestor(control: Control) -> ScrollContainer:
	var node: Node = control
	while node != null and not node is ScrollContainer:
		node = node.get_parent()
	return node as ScrollContainer


func visible_video(launcher: Node) -> TextureRect:
	for node in launcher.find_children("*", "TextureRect", true, false):
		var video := node as TextureRect
		if video.is_visible_in_tree() and video.texture != null and video.texture.get_size() == Vector2(64, 48):
			return video
	return null


func click_at(point: Vector2, button: MouseButton = MOUSE_BUTTON_LEFT) -> void:
	for pressed in [true, false]:
		var event := InputEventMouseButton.new()
		event.button_index = button
		event.pressed = pressed
		event.position = point
		event.global_position = point
		event.button_mask = MOUSE_BUTTON_MASK_LEFT if pressed and button == MOUSE_BUTTON_LEFT else 0
		get_viewport().push_input(event, true)
		await get_tree().process_frame


func tap(index: JoyButton) -> void:
	for pressed in [true, false]:
		var event := InputEventJoypadButton.new()
		event.button_index = index
		event.pressed = pressed
		Input.parse_input_event(event)
		await get_tree().process_frame
	if index == JOY_BUTTON_B:
		await wait_for_library()


func wait_for_library() -> void:
	var deadline := Time.get_ticks_msec() + 4000
	while label_shown(get_tree().current_scene, "Loading library…") and Time.get_ticks_msec() < deadline:
		await get_tree().process_frame


func move_axis(axis: JoyAxis, value: float) -> void:
	var event := InputEventJoypadMotion.new()
	event.axis = axis
	event.axis_value = value
	Input.parse_input_event(event)
	for frame in 3:
		await get_tree().process_frame


func fixture_document(tile: StringName) -> String:
	var game_id := String(tile).trim_prefix("Game_Catalog_").hex_decode().get_string_from_utf8()
	var url := "https://api.arcadary.org/v1/games/%s.json" % game_id
	return fixture_data().path_join("cache/documents").path_join(url.sha256_text() + ".cache")


func fixture_data() -> String:
	for argument in OS.get_cmdline_user_args():
		if argument.begins_with("--data="):
			return argument.trim_prefix("--data=")
	return ""


func hold_key(key: Key, pressed: bool) -> void:
	var event := InputEventKey.new()
	event.keycode = key
	event.physical_keycode = key
	event.pressed = pressed
	Input.parse_input_event(event)
	for frame in 3:
		await get_tree().process_frame


func has_video_colors(viewport: Viewport, video: TextureRect) -> bool:
	var image := viewport.get_texture().get_image()
	var scale := Vector2(image.get_size()) / viewport.get_visible_rect().size
	var rect := video.get_global_rect()
	var colorful := 0
	# Sample the interior of the video area. The blank panel and frame edges are gray.
	for y in range(1, 6):
		for x in range(1, 6):
			var pixel := Vector2i((rect.position + rect.size * Vector2(x, y) / 6.0) * scale)
			var color := image.get_pixelv(pixel)
			if maxf(color.r, maxf(color.g, color.b)) - minf(color.r, minf(color.g, color.b)) > 0.25:
				colorful += 1
	return colorful >= 5


func check(condition: bool, description: String) -> bool:
	if condition:
		print("PASS: ", description)
	else:
		push_error("FAIL: " + description)
		get_tree().quit(1)
	return condition
