#!/usr/bin/env python3
"""Download a paginated student export and build a PhotoViewer import.

Requires Python 3.10+ and Pillow (python3 -m pip install Pillow).
Pass the exported JSON pages as files and choose a new --output directory.
"""

import argparse
import json
import re
import shutil
import sys
import tempfile
import time
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor, as_completed
from datetime import datetime, timedelta, timezone
from http.client import HTTPException, IncompleteRead
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen

from PIL import Image, ImageOps


MAX_PHOTO_BYTES = 20 * 1024**2
MAX_PHOTO_PIXELS = 30_000_000
MAX_BATCH_BYTES = 512 * 1024**2
MAX_MANIFEST_BYTES = 2 * 1024**2
MAX_BATCH_PEOPLE = 2_000
SCHOOL_TIME = timezone(timedelta(hours=8))
GENDERS = {"male": "男", "female": "女"}
EXTENSIONS = {"JPEG": ".jpg", "PNG": ".png", "WEBP": ".webp"}


def read_students(page_paths):
    pages = [json.loads(path.read_text(encoding="utf-8-sig")) for path in page_paths]
    first_page = pages[0]
    total = first_page["totalItem"]
    page_size = first_page["pageSize"]
    if not 0 < total <= MAX_BATCH_PEOPLE or page_size <= 0:
        raise ValueError("导出名单数量或每页条数超出范围。")

    pages.sort(key=lambda page: page["pageCurrent"])
    page_count = (total + page_size - 1) // page_size
    if [page["pageCurrent"] for page in pages] != list(range(1, page_count + 1)):
        raise ValueError("请提供完整的名单分页，每页只提供一次。")

    students = []
    for index, page in enumerate(pages):
        expected = min(page_size, total - index * page_size)
        if (page["totalItem"], page["pageSize"], len(page["items"])) != (total, page_size, expected):
            raise ValueError(f"第 {index + 1} 页的分页信息或名单条数不一致。")
        students.extend(page["items"])
    if len({student["studentId"] for student in students}) != total:
        raise ValueError("导出名单中存在重复的学生记录。")
    return students


def build_person(student):
    name = (student.get("zhName") or "").strip()
    if not name:
        first_name = (student.get("firstName") or "").strip()
        last_name = (student.get("lastName") or "").strip()
        name = f"{first_name} {last_name}".strip()
    english_name = (student.get("enName") or "").strip() or None
    gender = GENDERS.get(student["gender"])
    grade = re.fullmatch(r"G([0-9]{1,2})", student["section"].strip())
    if not all((name, gender, grade)):
        raise ValueError("姓名、性别或年级缺失或格式不符。")

    timestamp = student["birthday"]
    if type(timestamp) is not int:
        raise ValueError("生日应为毫秒级 Unix 时间戳。")
    birth_date = datetime.fromtimestamp(timestamp / 1000, SCHOOL_TIME).date()
    return {
        "name": name,
        "englishName": english_name,
        "gender": gender,
        "grade": grade[1],
        "birthDate": birth_date.isoformat(),
    }


def download_photo(url, destination):
    request = Request(url, headers={"User-Agent": "Mozilla/5.0", "Accept": "image/*"})
    for attempt in range(3):
        try:
            with urlopen(request, timeout=30) as response, destination.open("wb") as output:
                shutil.copyfileobj(response, output)
                length = response.headers.get("Content-Length")
                if length is not None and output.tell() != int(length):
                    raise IncompleteRead(b"")
            return
        except HTTPError as error:
            error.close()
            if error.code not in (408, 429, 500, 502, 503, 504) or attempt == 2:
                raise ValueError(f"照片服务器返回 HTTP {error.code}。") from None
        except (URLError, HTTPException, TimeoutError, ConnectionError) as error:
            if attempt == 2:
                raise ValueError(f"下载失败（{type(error).__name__}）。") from None
        time.sleep(2**attempt)


def save_photos(url, numbers, folder):
    temporary = folder / f"{numbers[0]:04d}.part"
    download_photo(url, temporary)
    try:
        with Image.open(temporary) as image:
            extension = EXTENSIONS.get(image.format)
            if not extension or getattr(image, "n_frames", 1) != 1:
                raise ValueError("照片须为静态 JPEG、PNG 或 WebP。")
            image.verify()
    except (OSError, Image.DecompressionBombError):
        raise ValueError("下载文件不是可读取的照片。") from None

    first = temporary.with_suffix(extension)
    temporary.rename(first)
    results = {numbers[0]: first}
    for number in numbers[1:]:
        path = folder / f"{number:04d}{extension}"
        shutil.copyfile(first, path)
        results[number] = path
    return results


def optimize_photo(path, *, required=False):
    compressed = path.with_suffix(".part")
    with Image.open(path) as image:
        image.thumbnail((2000, 2000), Image.Resampling.LANCZOS)
        corrected = ImageOps.exif_transpose(image)
        options = {"quality": 90} if image.format != "PNG" else {}
        corrected.save(compressed, format=image.format, optimize=True, **options)
    saved = path.stat().st_size - compressed.stat().st_size
    if saved > 0 or required:
        compressed.replace(path)
        return saved
    compressed.unlink()
    return 0


def fit_import_limits(photos, manifest_size):
    optimized = set()
    for path in photos.values():
        with Image.open(path) as image:
            oversized = image.width * image.height > MAX_PHOTO_PIXELS
        if oversized or path.stat().st_size > MAX_PHOTO_BYTES:
            optimize_photo(path, required=True)
            with Image.open(path) as image:
                if image.width * image.height > MAX_PHOTO_PIXELS or path.stat().st_size > MAX_PHOTO_BYTES:
                    raise ValueError(f"照片 {path.name} 超过单张导入上限。")
            optimized.add(path)

    total = manifest_size + sum(path.stat().st_size for path in photos.values())
    candidates = sorted(photos.values(), key=lambda path: (-path.stat().st_size, path.name))
    for path in candidates:
        if total <= MAX_BATCH_BYTES:
            break
        if path not in optimized and (saved := optimize_photo(path)):
            total -= saved
            optimized.add(path)
    if total > MAX_BATCH_BYTES:
        raise ValueError(f"清单和照片合计仍超过批量导入的 {MAX_BATCH_BYTES // 1024**2} MiB 上限。")
    return total, len(optimized)


def build_batch(page_paths, output):
    if output.exists() or output.is_symlink():
        raise ValueError(f"输出位置已存在，请指定新目录：{output}")

    students = read_students(page_paths)
    people = []
    links = defaultdict(list)
    for number, student in enumerate(students, start=1):
        try:
            people.append(build_person(student))
            url = student["avatarUrl"].strip()
            parts = urlsplit(url)
            if parts.scheme != "https" or not parts.hostname or parts.username is not None:
                raise ValueError("头像地址须为有效的 HTTPS URL。")
        except (AttributeError, KeyError, ValueError, OverflowError, OSError) as error:
            raise ValueError(f"第 {number} 条资料有误：{error}") from None
        links[url].append(number)

    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".student-batch-", dir=output.parent) as directory:
        staging = Path(directory)
        folder = staging / "img"
        folder.mkdir()
        photos = {}
        failures = []
        next_update = 10
        with ThreadPoolExecutor(max_workers=8) as pool:
            pending = {pool.submit(save_photos, url, numbers, folder): numbers for url, numbers in links.items()}
            for future in as_completed(pending):
                try:
                    photos.update(future.result())
                except (OSError, ValueError) as error:
                    numbers = ", ".join(map(str, pending[future]))
                    failures.append((pending[future][0], f"第 {numbers} 张照片：{error}"))
                if len(photos) >= next_update or len(photos) == len(people):
                    print(f"已下载 {len(photos)}/{len(people)} 张照片。", flush=True)
                    next_update = (len(photos) // 10 + 1) * 10
        if failures:
            raise ValueError("\n".join(message for _, message in sorted(failures)))

        for number, person in enumerate(people, start=1):
            person["photoPath"] = f"img/{photos[number].name}"
        manifest = (json.dumps({"people": people}, ensure_ascii=False, indent=2) + "\n").encode("utf-8")
        if len(manifest) > MAX_MANIFEST_BYTES:
            raise ValueError("清单超过 2 MiB 上限。")
        total, optimized = fit_import_limits(photos, len(manifest))
        (staging / "batch.json").write_bytes(manifest)
        staging.rename(output)

    print(f"已生成 {len(people)} 人的批次，合计 {total / 1024**2:.2f} MiB，压缩 {optimized} 张照片。")
    print(output)


def main():
    parser = argparse.ArgumentParser(description="从学生名单分页生成 PhotoViewer 批量导入文件夹。")
    parser.add_argument("pages", type=Path, nargs="+", help="名单导出的 JSON 文件")
    parser.add_argument("-o", "--output", type=Path, required=True, help="新建的批次输出文件夹")
    args = parser.parse_args()
    try:
        build_batch(args.pages, args.output.expanduser().absolute())
    except (OSError, KeyError, TypeError, ValueError) as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
