#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""FFmpeg delogo watermark-removal plugin."""

import argparse
import json
import os
import subprocess
import sys
from pathlib import Path


def resolve_tool(name: str) -> str:
    executable = f"{name}.exe" if os.name == "nt" else name
    bundled = Path(__file__).resolve().parents[2] / "tools" / "ffmpeg" / executable
    return str(bundled) if bundled.exists() else executable


def check_ffmpeg(ffmpeg: str):
    try:
        result = subprocess.run(
            [ffmpeg, "-version"], capture_output=True, text=True, timeout=5
        )
        return result.returncode == 0
    except Exception:
        return False


def get_video_dimensions(input_file: Path) -> tuple[int, int]:
    try:
        result = subprocess.run(
            [
                resolve_tool("ffprobe"),
                "-v",
                "error",
                "-select_streams",
                "v:0",
                "-show_entries",
                "stream=width,height",
                "-of",
                "csv=s=x:p=0",
                str(input_file),
            ],
            capture_output=True,
            text=True,
            timeout=10,
            encoding="utf-8",
            errors="ignore",
        )
        if result.returncode != 0:
            return 0, 0
        parts = result.stdout.strip().split("x")
        if len(parts) != 2:
            return 0, 0
        return int(parts[0]), int(parts[1])
    except Exception:
        return 0, 0


def remove_watermark(input_path: str, video_url: str) -> dict:
    del video_url
    try:
        input_file = Path(input_path)
        if not input_file.exists():
            return {
                "success": False,
                "outputPath": None,
                "message": f"输入文件不存在: {input_path}",
            }
        ffmpeg = resolve_tool("ffmpeg")
        if not check_ffmpeg(ffmpeg):
            return {
                "success": False,
                "outputPath": None,
                "message": "FFmpeg未安装，请先安装FFmpeg",
            }

        video_width, video_height = get_video_dimensions(input_file)
        if video_width <= 0 or video_height <= 0:
            return {
                "success": False,
                "outputPath": None,
                "message": "无法读取视频尺寸",
            }

        output_path = input_file.parent / f"{input_file.stem}_clean{input_file.suffix}"
        logo_width = min(200, max(1, video_width - 2))
        logo_height = min(100, max(1, video_height - 2))
        logo_x = max(0, video_width - logo_width - 1)
        logo_y = max(0, video_height - logo_height - 1)
        delogo = (
            f"delogo=x={logo_x}:y={logo_y}:w={logo_width}:h={logo_height}:show=0"
        )
        cmd = [
            ffmpeg,
            "-y",
            "-i",
            str(input_file),
            "-vf",
            delogo,
            "-c:a",
            "copy",
            "-preset",
            "fast",
            str(output_path),
        ]
        result = subprocess.run(
            cmd,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="ignore",
        )
        if result.returncode == 0 and output_path.exists():
            file_size = output_path.stat().st_size
            return {
                "success": True,
                "outputPath": str(output_path.absolute()),
                "message": f"去水印完成，输出文件: {file_size / 1024 / 1024:.2f} MB",
            }
        error_msg = result.stderr[-500:] if result.stderr else "未知错误"
        return {
            "success": False,
            "outputPath": None,
            "message": f"FFmpeg处理失败: {error_msg}",
        }
    except Exception as exc:
        return {
            "success": False,
            "outputPath": None,
            "message": f"处理异常: {exc}",
        }


def main():
    parser = argparse.ArgumentParser(description="视频去水印插件")
    parser.add_argument("--input", required=True, help="输入视频路径")
    parser.add_argument("--url", required=True, help="视频URL（用于参考）")
    args = parser.parse_args()
    result = remove_watermark(args.input, args.url)
    print(json.dumps(result, ensure_ascii=False, indent=2))
    sys.exit(0 if result["success"] else 1)


if __name__ == "__main__":
    main()
