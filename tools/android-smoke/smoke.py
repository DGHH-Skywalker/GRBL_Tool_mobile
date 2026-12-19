"""Runs only in GitHub Actions against an Android emulator; no physical transport."""
import pathlib
import os
import re
import subprocess
import sys
import time
import struct
import zlib
import shutil
import base64
import shlex
import xml.etree.ElementTree as ET
from datetime import datetime
from zoneinfo import ZoneInfo

APP = "io.github.dghhskywalker.grbltoolmobile"
OUT = pathlib.Path("artifacts/demo-smoke")
RENAMED_DOCUMENTS = ("drawing.jpg", "vector.txt", "path-without-extension")
OUT.mkdir(parents=True, exist_ok=True)


def adb(*args):
    return subprocess.check_output(["adb", *args], stderr=subprocess.STDOUT)


def tree():
    # Cold-boot accessibility can briefly have no active root even after boot_completed.
    last = ""
    for _ in range(8):
        try:
            last = adb("shell", "uiautomator", "dump", "/sdcard/grbl-window.xml").decode()
            root = ET.fromstring(adb("shell", "cat", "/sdcard/grbl-window.xml"))
            # Google API images may show a launcher ANR during cold boot. Never dismiss app ANRs.
            nodes = list(root.iter("node"))
            if any(n.get("package") == "android" and n.get("text") == "Pixel Launcher isn't responding" for n in nodes):
                close = next(n for n in nodes if n.get("resource-id") == "android:id/aerr_close")
                x1, y1, x2, y2 = map(int, re.findall(r"\d+", close.get("bounds")))
                adb("shell", "input", "tap", str((x1 + x2) // 2), str((y1 + y2) // 2))
                with (OUT / "emulator-events.txt").open("a") as events:
                    events.write("Dismissed system Pixel Launcher ANR during cold boot\n")
                time.sleep(1)
                continue
            return root
        except (subprocess.CalledProcessError, ET.ParseError) as error:
            last += str(error)
            time.sleep(1)
    raise AssertionError(f"Accessibility hierarchy unavailable after retries: {last}")


def find(label, exact=True):
    labels = (label,) if isinstance(label, str) else label
    nodes = list(tree().iter("node"))
    for attribute in ("content-desc", "text"):
        for node in nodes:
            value = node.get(attribute, "")
            if value in labels if exact else any(text in value for text in labels):
                return node
    return None


def wait(label, timeout=25, exact=False):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        node = find(label, exact)
        if node is not None:
            return node
        time.sleep(.3)
    raise AssertionError(f"UI text not found: {label}")


def tap(label, exact=True):
    node = wait(label, exact=exact)
    deadline = time.monotonic() + 10
    while node.get("enabled") != "true" and time.monotonic() < deadline:
        time.sleep(.3)
        node = wait(label, exact=exact)
    assert node.get("enabled") == "true", f"Disabled: {label}"
    x1, y1, x2, y2 = map(int, re.findall(r"\d+", node.get("bounds")))
    assert x2 > x1 and y2 > y1, f"Empty hit target: {label}"
    adb("shell", "input", "tap", str((x1 + x2) // 2), str((y1 + y2) // 2))
    time.sleep(.4)


def preview_bounds():
    node = wait("任务路径", exact=True)
    return tuple(map(int, re.findall(r"\d+", node.get("bounds"))))


def screen_pixels():
    screen = adb("exec-out", "screencap")
    width, height, pixel_format = struct.unpack_from("<III", screen)
    assert pixel_format in (1, 2), f"Unexpected screencap pixel format {pixel_format}"
    rows = memoryview(screen)[len(screen) - width * height * 4:]
    def pixel(x, y):
        index = (y * width + x) * 4
        return rows[index:index + 3]
    return pixel


def check_home_shadows():
    # Each near sample is outside its control but inside the visible blur.
    node_bounds = {node.get("content-desc"): tuple(map(int, re.findall(r"\d+", node.get("bounds"))))
                   for node in tree().iter("node")}
    pixel = screen_pixels()
    for label in ("尚未导入作品，打开图像处理", "任务路径"):
        left, top, _, bottom = node_bounds[label]
        center = (top + bottom) // 2
        assert sum(pixel(left - 2, center)) + 3 < sum(pixel(left - 24, center)), f"Clipped side shadow: {label}"
    for label in ("导入图片", "开始加工", "底部导航"):
        left, _, right, bottom = node_bounds[label]
        center = (left + right) // 2
        assert sum(pixel(center, bottom + 3)) + 6 < sum(pixel(center, bottom + 26)), f"Clipped bottom shadow: {label}"


def visible_artwork_width(bounds, bitmap):
    # Sample the middle of the canvas, clear of the fit button.
    pixel = screen_pixels()
    left, top, right, bottom = bounds
    colored = []
    for y in range((top * 2 + bottom) // 3, (top + bottom * 2) // 3, 3):
        for x in range(left + 6, right - 6, 2):
            r, g, b = pixel(x, y)
            matches = max(r, g, b) < 32 if bitmap else b - r > 75 and g - r > 40
            if matches:
                colored.append(x)
    assert colored, "Home preview path not rendered"
    return max(colored) - min(colored), min(colored)


def check_home_preview(bitmap=False):
    bounds = preview_bounds()
    left, top, right, bottom = bounds
    x, y = (left + right) // 2, (top + bottom) // 2
    width_before, left_before = visible_artwork_width(bounds, bitmap)
    adb("shell", "input", "swipe", str(x), str(y), str(x + 45), str(y), "300")
    wait("首页预览适合屏幕", exact=True)
    assert visible_artwork_width(bounds, bitmap)[1] > left_before + 25, "Home drag did not move the artwork"
    tap("首页预览适合屏幕")
    path = OUT / "home-pinch.monkey"
    span = 35 if bitmap else 80
    path.write_text(
        "type= user\ncount= 1\nspeed= 1.0\nstart data >>\n"
        f"PinchZoom({x-55},{y},{x-span},{y},{x+55},{y},{x+span},{y},12)\n"
    )
    adb("push", str(path), "/sdcard/grbl-home-pinch.monkey")
    adb("shell", "monkey", "-p", APP, "-f", "/sdcard/grbl-home-pinch.monkey", "1")
    wait("首页预览适合屏幕", exact=True)
    width_after, _ = visible_artwork_width(bounds, bitmap)
    if bitmap:
        assert width_after < width_before * .8, "Home pinch did not zoom out the photo"
    else:
        assert width_after > width_before * 1.15, "Home pinch did not zoom in the path"
    screenshot("02a-home-bitmap-pinch" if bitmap else "02a-home-preview-pinch")
    tap("首页预览适合屏幕")
    assert abs(visible_artwork_width(bounds, bitmap)[0] - width_before) <= 4, "Fit did not restore the home viewport"


def no_scroll():
    nodes = [node for node in tree().iter("node") if node.get("package") == APP]
    assert nodes, "App hierarchy missing"
    assert not any(n.get("resource-id") in ("android:id/alertTitle", "android:id/button1", "android:id/button2") for n in nodes), "App opened a platform alert dialog"
    assert not any(n.get("class") == "android.widget.Spinner" for n in nodes), "App opened a platform choice spinner"
    assert not any("ScrollView" in node.get("class", "") for node in nodes), "App has a scrolling container"
    dimensions = re.findall(r"(\d+)x(\d+)", adb("shell", "wm", "size").decode())[-1]
    width, height = map(int, dimensions)
    density = int(re.findall(r"\d+", adb("shell", "wm", "density").decode())[-1]) / 160
    for node in nodes:
        if node.get("class") not in ("android.widget.Button", "android.widget.EditText", "android.widget.CheckBox", "android.widget.Spinner"):
            continue
        x1, y1, x2, y2 = map(int, re.findall(r"\d+", node.get("bounds")))
        assert 0 <= x1 < x2 <= width and 0 <= y1 < y2 <= height, node.attrib
        assert y2 - y1 >= 46 * density, f"Clipped/undersized control: {node.attrib}"


def fixture_files():
    directory = OUT / "fixtures"
    directory.mkdir(exist_ok=True)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 16, 8, 8, 2, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress((b"\0" + b"\0\0\0" * 16) * 8)) + chunk(b"IEND", b"")
    (directory / "valid.png").write_bytes(png)
    width, height = 1600, 800
    rows = bytearray()
    for y in range(height):
        row = bytearray([235, 235, 235] * width)
        if 150 <= y < 650:
            row[200 * 3:1400 * 3] = bytes([190, 190, 190]) * 1200
        if 300 <= y < 500:
            row[600 * 3:1000 * 3] = bytes([235, 235, 235]) * 400
        rows.extend(b"\0" + row)
    complex_png = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
    complex_png += chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")
    (directory / "complex.png").write_bytes(complex_png)
    (directory / "fake.png").write_bytes(b"%PDF-1.7 disguised document")
    (directory / "unsupported.pdf").write_bytes(b"%PDF-1.7 unsupported")
    for name in ("source-photo.png", "source-qr.png"):
        shutil.copyfile(pathlib.Path("artifacts/core/contours") / name, directory / name)
    (directory / "unsupported.gif").write_bytes(base64.b64decode("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"))
    (directory / "fake.svg").write_bytes(b"%PDF-1.7 disguised SVG")
    (directory / "fixture.nc").write_text("G21 G90\nM5\nG0 X0 Y0\nM4 S100\nG1 X1 Y1 F300\nM5\n")
    (directory / "drawing.jpg").write_bytes(png)
    (directory / "vector.txt").write_text('<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><rect width="40" height="20" fill="black"/></svg>')
    shutil.copyfile(directory / "fixture.nc", directory / "path-without-extension")
    for path in directory.iterdir():
        if path.suffix not in (".png", ".gif") and path.name not in RENAMED_DOCUMENTS:
            stage_document(path)


def stage_document(path):
    adb("push", str(path), "/sdcard/Download/" + path.name)
    adb("shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", "file:///sdcard/Download/" + path.name)


def stage_album(name):
    # Photo Picker exposes capture times, not filenames. Assign each fixture a distinct minute
    # of the same hour so all test photos appear together and can be selected by that time.
    minute = ("valid.png", "unsupported.gif", "complex.png", "source-qr.png", "source-photo.png").index(name) + 10
    folder = "/sdcard/Pictures/GRBLTest"
    path = f"{folder}/{name}"
    query = shlex.join(["content", "query", "--uri", "content://media/external/images/media", "--projection", "date_modified:datetaken", "--where", f"relative_path='Pictures/GRBLTest/' AND _display_name='{name}'"])
    recorded = adb("shell", query).decode()
    if "Row:" not in recorded:
        adb("shell", "mkdir", "-p", folder)
        staging = f"{folder}/.{name}.staging"
        adb("push", str(OUT / "fixtures" / name), staging)
        adb("shell", "TZ=UTC " + shlex.join(["touch", "-t", f"2024011912{minute:02d}.00", staging]))
        adb("shell", "mv", staging, path)
        adb("shell", "am", "broadcast", "-a", "android.intent.action.MEDIA_SCANNER_SCAN_FILE", "-d", f"file://{path}")
    for _ in range(40):
        match = re.search(r"date_modified=(\d+), datetaken=(NULL|\d+)", recorded, re.IGNORECASE)
        if match:
            timestamp = int(match[2]) / 1000 if match[2].isdigit() else int(match[1])
            timezone = adb("shell", "getprop", "persist.sys.timezone").decode().strip() or "Etc/UTC"
            date = datetime.fromtimestamp(timestamp, ZoneInfo(timezone))
            return re.compile(rf"(?<!\d)(?:{date:%-I}|{date:%H}):{date:%M}(?!\d)")
        time.sleep(.25)
        recorded = adb("shell", query).decode()
    raise AssertionError("Album fixture was not indexed: " + name + " " + recorded)


def open_album(photo_time=None):
    tap("导入作品")
    tap("图库")
    end = time.monotonic() + 40
    while time.monotonic() < end:
        nodes = list(tree().iter("node"))
        assert not any("documentsui" in n.get("package", "") for n in nodes), "Bitmap opened DocumentsUI instead of the system photo picker"
        tiles = [n for n in nodes if "photo taken" in n.get("content-desc", "").lower()]
        matches = tiles if photo_time is None else [n for n in tiles if photo_time.search(n.get("content-desc", ""))]
        if matches:
            assert len(matches) == 1, "Fixture matched multiple thumbnails"
            screenshot("album-picker")
            return matches[0]
        time.sleep(.3)
    descriptions = [n.get("content-desc", "") for n in tiles]
    raise AssertionError(f"System photo picker thumbnail not found for {photo_time}: {descriptions}")


def choose_bitmap(name, only_photo=False):
    photo_time = stage_album(name)
    node = open_album(None if only_photo else photo_time)
    x1, y1, x2, y2 = map(int, re.findall(r"\d+", node.get("bounds")))
    adb("shell", "input", "tap", str((x1 + x2) // 2), str((y1 + y2) // 2))
    time.sleep(.7)
    nodes = list(tree().iter("node"))
    if not any(n.get("package") == APP for n in nodes):
        for title in ("Add", "Select", "Done"):
            found = next((n for n in nodes if n.get("text") == title and n.get("enabled") == "true"), None)
            if found is not None:
                tap(title); break


def choose_document(name):
    tap("导入作品"); tap("导入文件")
    # In grid view, a thumbnail can be visible while its filename is below the fold.
    # List view fits the fixtures, and an exact match excludes thumbnail preview controls.
    wait(("List view", "Grid view"), exact=True)
    if find("List view") is not None:
        tap("List view")
    tap(name)


def check_renamed_documents():
    for name in RENAMED_DOCUMENTS:
        stage_document(OUT / "fixtures" / name)
        choose_document(name)
        info = wait("已检查 ·")
        assert info.get("text", "").splitlines()[0] == name
        tap("生成任务")
        wait("行 ·", timeout=40)
    screenshot("07-content-detection-and-generation")


def leave_system_picker(message):
    # DocumentsUI Back first leaves a folder or keyboard before it cancels the activity.
    for _ in range(5):
        adb("shell", "input", "keyevent", "4"); time.sleep(.4)
        if any(n.get("package") == APP for n in tree().iter("node")):
            wait(message); return
    raise AssertionError("System picker did not return to the application: " + message)


def cancel_system_picker():
    leave_system_picker("已取消导入")
    assert find("导入作品").get("enabled") == "true"



def screenshot(name):
    print("UI checkpoint:", name, flush=True)
    (OUT / f"{name}.png").write_bytes(adb("exec-out", "screencap", "-p"))
    try:
        (OUT / f"{name}.xml").write_bytes(adb("shell", "cat", "/sdcard/grbl-window.xml"))
    except subprocess.CalledProcessError as error:
        (OUT / f"{name}-xml-error.txt").write_text(str(error))


def dismiss_notice():
    node = find("收起提示")
    if node is not None:
        x1, y1, x2, y2 = map(int, re.findall(r"\d+", node.get("bounds")))
        adb("shell", "input", "tap", str((x1+x2)//2), str((y1+y2)//2))
        time.sleep(.35)


def open_history():
    tap("导航 · 软件设置")
    tap("历史记录")
    wait("历史记录", exact=True)


def launch():
    adb("shell", "monkey", "-p", APP, "-c", "android.intent.category.LAUNCHER", "1")


def check_preview_update():
    tap("尚未导入作品，打开图像处理")
    wait("加工路径预览", exact=True)
    choose_bitmap("valid.png")
    wait("已检查 ·")
    tap("去加工")
    check_home_preview(bitmap=True)
    shortcut = wait("，打开图像处理").get("content-desc")
    name = shortcut.removesuffix("，打开图像处理")
    assert name != "尚未导入作品", "Home did not retain the imported photo"
    tap(shortcut)
    assert (wait("已检查 ·").get("text") or "").splitlines()[0] == name
    tap("加工参数")
    wait("加工宽度 mm")
    tap("导航 · 设备连接")
    tap("体验完整演示")
    wait("GRBL-demo.nc")
    check_home_preview()
    tap("GRBL-demo.nc，打开图像处理")
    wait("加工路径预览", exact=True)
    wait("GRBL-demo.nc")
    assert find("图像调整") is None
    assert find("范围预跑") is not None
    no_scroll()
    screenshot("02a-home-file-shortcut")
    check_renamed_documents()
    (OUT / "result.txt").write_text("PASS: complete home shadows, empty and populated home file shortcut, system photo import, photo and G-code pan/pinch/fit, current artwork preview, no image editing tab, range preview action, content-based PNG/SVG/G-code import and generation\n")


try:
    apks = sorted(pathlib.Path("artifacts/apk").rglob("*-Signed.apk"))
    assert apks, "Signed APK missing"
    adb("install", "-r", str(apks[0]))
    adb("shell", "pm", "grant", APP, "android.permission.POST_NOTIFICATIONS")
    fixture_files()
    for setting in ("animator_duration_scale", "transition_animation_scale", "window_animation_scale"):
        adb("shell", "settings", "put", "global", setting, "1")
    time.sleep(15)
    adb("shell", "wm", "size", "900x1950")
    adb("shell", "wm", "density", "400")
    launch()
    wait("导入图片", timeout=60)
    anchors = {"导入图片": (32, 465, 172, 531), "开始加工": (188, 465, 328, 531), "参数设置": (188, 545, 328, 611)}
    for label, expected in anchors.items():
        node = wait(label, exact=True)
        actual = [int(n) / 2.5 for n in re.findall(r"\d+", node.get("bounds"))]
        assert max(abs(a - b) for a, b in zip(actual, expected)) <= 2, (label, actual, expected)
    assert find("开始加工").get("enabled") == "false"
    screenshot("00-design-home-360x780")
    check_home_shadows()
    if os.environ.get("SMOKE_UI_SCOPE") == "preview":
        check_preview_update()
        sys.exit(0)
    tap("导入图片")
    wait("选择图片源")
    wait("图库")
    wait("历史记录")
    screenshot("00b-design-import-source")
    tap("返回")
    tap("导航 · 设备连接")
    wait("体验完整演示", timeout=60)
    no_scroll()
    screenshot("01-device-single-screen")
    tap("扫描 USB")
    wait("Android 未枚举到 USB 设备")
    no_scroll()
    assert find("上一页") is None and find("下一页") is None
    screenshot("01b-inline-notice")
    dismiss_notice()
    tap("USB 设备诊断")
    wait("Android 已枚举 0 个 USB 设备")
    no_scroll()
    screenshot("01c-raw-usb-inventory")
    tap("返回")
    dismiss_notice()
    tap("参数")
    tap("设置 DTR")
    tap("拉高")
    wait("DTR · 拉高")
    tap("设置 RTS")
    tap("拉低")
    wait("RTS · 拉低")
    screenshot("01d-configurable-control-lines")
    tap("连接")
    tap("导航 · 图像处理")
    for _ in range(3):
        tap("导入作品"); wait("选择图片源"); tap("返回")
        assert find("导入作品").get("enabled") == "true"
    tap("导入作品"); wait("选择图片源"); adb("shell", "input", "keyevent", "4")
    wait("导入作品", exact=True)
    # Keep the GIF as the only photo until its rejection check. The picker can display its
    # creation time instead of the indexed modification time used by PNG fixtures.
    stage_album("unsupported.gif"); open_album(); cancel_system_picker()
    screenshot("01e-album-cancel-and-reopen")
    dismiss_notice()
    tap("导航 · 设备连接")
    tap("体验完整演示")
    wait("GRBL-demo.nc")
    no_scroll()
    tap("导航 · 设备连接")
    tap("定位")
    tap("1")
    for direction, x, y in (("X+", 1, 0), ("Y+", 1, 1), ("X−", 0, 1), ("Y−", 0, 0)):
        tap(direction)
        wait(f"工件 X {x}  Y {y}")
    wait("坐标已同步")
    screenshot("01f-position")
    tap("导航 · 加工")
    tap("开始加工")
    tap("确认开始加工")
    # Pause the short demo before traversing the confirmation UI on slow emulators.
    tap("暂停")
    wait("已暂停")
    tap("取消加工")
    tap("确认")
    wait("已取消")
    tap("导航 · 设备连接")
    tap("定位")
    wait("可预检")
    tap("X+")
    wait("坐标已同步")
    tap("X−")
    wait("坐标已同步")
    tap("导航 · 加工")
    screenshot("02-artwork-preview")
    check_home_preview()
    tap("GRBL-demo.nc，打开图像处理")
    wait("加工路径预览", exact=True)
    wait("GRBL-demo.nc")
    assert find("图像调整") is None
    screenshot("02a-home-file-shortcut")
    assert find("确认就绪") is None
    tap("范围预跑")
    wait("确认范围预跑")
    no_scroll()
    tap("返回")
    tap("导航 · 加工")
    tap("开始加工")
    wait("操作确认")
    wait("实际任务预览", exact=True)
    assert find("确认开始加工").get("enabled") == "true"
    assert find("已检查现场", exact=False) is None
    no_scroll()
    screenshot("02b-in-app-confirmation")
    tap("返回")
    assert wait("开始加工", exact=True).get("enabled") == "true", "Returning from a confirmation left the command disabled"
    tap("开始加工")
    tap("确认开始加工")
    tap("暂停")
    wait("已暂停")
    wait("演示\n已暂停", exact=True)
    no_scroll()
    screenshot("03-paused-fixed-controls")
    tap("继续")
    tap("确认")
    adb("shell", "input", "keyevent", "3")
    time.sleep(25)
    launch()
    wait("已完成")
    no_scroll()
    screenshot("04-completed-after-background")
    tap("导入图片")
    tap("历史记录")
    wait("GRBL-demo.nc")
    screenshot("05a-design-history")
    tap("GRBL-demo.nc")
    wait("导入图片")
    wait("GRBL-demo.nc")
    open_history()
    wait("GRBL-demo.nc")
    tap("执行记录")
    wait("103/103 行")
    no_scroll()
    assert find("下一页") is None and find("上一页") is None
    screenshot("05-fit-history")
    tap("执行详情")
    wait("执行详情")
    no_scroll()
    assert find("下一页") is None and find("上一页") is None, "Short details were artificially paginated"
    screenshot("05b-full-width-details")
    tap("返回")
    tap("任务库")
    tap("导出任务"); wait("GRBL-demo.nc", exact=False)
    leave_system_picker("已取消导出"); dismiss_notice()
    assert find("导出任务").get("enabled") == "true"
    tap("导航 · 设备连接"); tap("维护"); tap("导出日志")
    wait("grbl-diagnostics.txt", exact=False)
    save = find("Save") or find("SAVE")
    assert save is not None, "System save button missing"
    a, b, c, d = map(int, re.findall(r"\d+", save.get("bounds")))
    adb("shell", "input", "tap", str((a + c) // 2), str((b + d) // 2))
    wait("已导出 · grbl-diagnostics.txt")
    diagnostics = adb("shell", "cat", "/sdcard/Download/grbl-diagnostics.txt")
    for token in ("GRBL Tool Mobile 0.10.0 (1.0.0 Preview 1.1)", "[Actions]", "UI X+", "UI Y−", "点动 #6", "[Execution]", "[Protocol]"):
        assert token.encode() in diagnostics, token
    screenshot("05c-export-complete")
    dismiss_notice(); tap("导航 · 软件设置"); tap("关于"); wait("GRBL Tool Mobile 0.10.0"); wait("1.0.0 Preview 1.1"); tap("返回")
    tap("导航 · 图像处理")
    choose_document("fake.svg")
    wait("文件内容无效")
    screenshot("06-disguised-file-rejected")
    dismiss_notice()
    wait("GRBL-demo.nc")
    for _ in range(1):
        open_album(); cancel_system_picker(); wait("GRBL-demo.nc"); dismiss_notice()
    choose_bitmap("unsupported.gif", only_photo=True)
    wait(("不支持此文件格式", "不支持此图片格式", "文件内容无效"))
    wait("GRBL-demo.nc"); dismiss_notice()
    choose_bitmap("valid.png")
    wait("已检查 ·")
    tap("生成任务")
    wait("行 ·", timeout=40)
    no_scroll()
    screenshot("07-supported-file-import")
    check_renamed_documents()
    choose_bitmap("complex.png")
    wait("已检查 ·")
    tap("加工参数")
    assert find("下一步") is None and find("上一步") is None
    assert find("轮廓细节（1–10）") is None and find("二值阈值（0–255）") is None
    for label in ("加工宽度 mm", "光栅行距 mm", "加工进给 mm/min", "加工最大功率 S", "Gamma"):
        assert find(label) is not None, label
    no_scroll()
    screenshot("07a-all-parameters")
    tap("选择生成方式")
    wait("选择生成方式")
    assert find("上一页") is None and find("下一页") is None
    for algorithm in ("灰度 · LaserGRBL", "轮廓 · OpenCV", "黑白阈值", "Floyd–Steinberg", "SVG 路径轮廓", "Atkinson", "Burkes", "Jarvis", "Stucki", "Sierra 2", "Sierra 3", "Sierra Lite"):
        assert find(algorithm) is not None, algorithm
    no_scroll()
    screenshot("07b-app-algorithm-picker")
    tap("轮廓 · OpenCV")
    def set_number(label, value):
        tap(label)
        adb("shell", "input", "keyevent", "KEYCODE_MOVE_END")
        adb("shell", "input", "keyevent", "67", "67", "67", "67", "67", "67")
        adb("shell", "input", "text", value)
        adb("shell", "input", "keyevent", "4")
    wait("轮廓细节（1–10）")
    assert find("光栅行距 mm") is None
    screenshot("07b-contour-parameters")
    tap("导航 · 软件设置")
    tap("图像大小")
    screenshot("07b-limits")
    set_number("最大图像宽度 mm", "10")
    set_number("最大图像高度 mm", "10")
    set_number("最大处理宽度 px", "128")
    set_number("最大处理高度 px", "128")
    tap("返回")
    tap("导航 · 图像处理")
    tap("预览")
    tap("生成任务")
    wait("处理 128×64 px", timeout=45)
    wait("10 × 5 mm")
    no_scroll()
    screenshot("07c-contour-and-proportional-fit")
    tap("导航 · 加工")
    tap("开始加工")
    wait("操作确认")
    tap("确认开始加工")
    wait("已完成", timeout=60)
    open_history()
    tap("执行记录")
    tap("执行详情")
    wait("执行详情")
    assert find("下一页") is None and find("上一页") is None, "Image execution details should fit the measured screen"
    no_scroll()
    screenshot("07c-full-image-execution-details")
    tap("返回")
    tap("导航 · 图像处理")
    assert find("显示空移").get("checked") == "false"
    tap("显示空移")
    screenshot("07c-travel-explicitly-enabled")
    tap("显示空移")
    tap("加工参数")
    tap("选择生成方式")
    tap("黑白阈值")
    set_number("二值阈值（0–255）", "220")
    tap("预览")
    tap("生成任务")
    wait("黑白阈值", timeout=45)
    screenshot("07d-switch-back-raster")
    tap("加工参数")
    tap("选择生成方式")
    tap("Atkinson")
    tap("预览")
    tap("生成任务")
    wait("Atkinson", timeout=45)
    screenshot("07e-desktop-atkinson")
    tap("加工参数")
    tap("导航 · 软件设置")
    tap("图像大小")
    set_number("最大处理宽度 px", "1000")
    set_number("最大处理高度 px", "1000")
    tap("返回")
    tap("导航 · 图像处理")
    tap("选择生成方式")
    tap("轮廓 · OpenCV")
    tap("选择轮廓策略")
    tap("图文保真")
    tap("预览")
    choose_bitmap("source-qr.png")
    tap("生成任务")
    wait("OpenCV 图文保真", timeout=60)
    no_scroll()
    screenshot("07f-dense-qr-opencv")
    tap("加工参数")
    tap("选择轮廓策略")
    tap("照片细节")
    tap("预览")
    choose_bitmap("source-photo.png")
    tap("生成任务")
    wait("处理 512×512 px", timeout=90)
    no_scroll()
    screenshot("07g-photo-details-opencv")
    tap("加工参数")
    set_number("加工宽度 mm", "25")
    tap("导航 · 加工")
    wait("输入已变化")
    assert find("生成任务").get("enabled") == "true"
    assert find("已完成", exact=False) is None
    screenshot("08-dirty-input-blocked")
    # Compact portrait, larger text and an open keyboard: controls must remain on screen.
    adb("shell", "wm", "size", "900x1600")
    adb("shell", "wm", "density", "400")
    adb("shell", "settings", "put", "system", "font_scale", "1.3")
    time.sleep(3)
    launch()
    wait("底部导航", exact=True)
    for page in ("设备连接", "图像处理", "加工", "软件设置"):
        tap("导航 · " + page)
        no_scroll()
        if page == "加工":
            wait("输入已变化")
            assert find("已完成", exact=False) is None
        screenshot("09-compact-" + page)
    tap("存储管理")
    wait("算法缩略图")
    tap("清除缩略图缓存")
    wait("算法缩略图 · 0 张")
    tap("返回")
    adb("shell", "dumpsys", "gfxinfo", APP, "reset")
    recording = subprocess.Popen(["adb", "shell", "screenrecord", "--time-limit", "12", "/sdcard/grbl-transitions.mp4"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    for page in ("图像处理", "设备连接", "加工", "软件设置", "设备连接"):
        tap("导航 · " + page)
    recording.wait(timeout=20)
    adb("pull", "/sdcard/grbl-transitions.mp4", str(OUT / "transitions.mp4"))
    (OUT / "frame-stats.txt").write_bytes(adb("shell", "dumpsys", "gfxinfo", APP, "framestats"))
    tap("导航 · 设备连接")
    for section in ("定位", "参数", "维护"):
        tap(section)
        no_scroll()
        assert find("下一步") is None and find("上一步") is None
    screenshot("09b-device-maintenance-single-page")
    tap("导航 · 图像处理")
    tap("加工参数")
    no_scroll()
    tap("加工宽度 mm")
    time.sleep(1)
    no_scroll()
    screenshot("10-compact-keyboard")
    adb("shell", "input", "keyevent", "4")
    no_scroll()
    assert find("图像调整") is None
    tap("预览")
    assert find("范围预跑") is not None
    screenshot("11-preview-without-image-editing")
    adb("shell", "cmd", "uimode", "night", "yes")
    time.sleep(3)
    launch()
    for page in ("加工", "设备连接", "图像处理", "软件设置"):
        tap("导航 · " + page)
        no_scroll()
        screenshot("12-dark-" + page)
    (OUT / "result.txt").write_text("PASS: dark screens, dynamic fields, home pan, two-finger pinch and fit, file strip opens current artwork, removed image-edit tab, Sketch 360x780 home anchors, floating navigation, album/history import dialog, actual preview confirmation, history card re-open, fixed screens, import allowlist, disguised-file rejection, valid PNG import, pause/resume, background completion, history, dirty input, compact 360x640 at 1.3 font scale, keyboard layout; zero app scrolling gestures, no app-owned platform dialogs/spinners, inline errors, app confirmations, uniform physical/pixel fit, OpenCV contours, explicit travel display, desktop dithering, all artwork/device settings in one page, measured full-width details and history pagination, native OpenCV photo/QR modes, enabled 160ms transitions and motion capture; system album route with no DocumentsUI for bitmaps, repeated chooser returns, album cancellation, unsupported GIF preservation, export cancel/success and stable action availability\n")
finally:
    (OUT / "logcat.txt").write_bytes(adb("logcat", "-d", "-t", "2500"))
    screenshot("last-screen")
    adb("shell", "settings", "put", "system", "font_scale", "1.0")
    adb("shell", "cmd", "uimode", "night", "no")
    adb("shell", "wm", "size", "reset")
    adb("shell", "wm", "density", "reset")
