#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
اعتبارسنجی پروفایل‌های مودم نت‌سنج (استاندارد NMP-1) — برای CI و اجرای محلی.

کارها:
  1) خودِ Schema باید معتبر draft-07 باشد.
  2) همه‌ی پروفایل‌های رسمی profiles/modems/*.json باید با Schema بخوانند
     و sha256 آن‌ها با index.json جور باشد.
  3) نمونه‌های نامعتبر tests/NetSanj.Tests/fixtures/invalid/*.json باید
     توسط Schema رد شوند — یا (اگر ایرادشان فقط «معنایی» است و Schema
     نمی‌بیندشان) در فهرست SEMANTIC_ONLY باشند تا تست‌های C# ردشان کنند.

اجرا:  python3 tools/validate_profiles.py
نیاز:  pip install jsonschema
"""
import hashlib
import json
import os
import sys

try:
    from jsonschema import Draft7Validator
except ImportError:
    print("jsonschema نصب نیست — pip install jsonschema")
    sys.exit(2)

# کنسول ویندوز ممکن است cp1252 باشد و چاپ فارسی UnicodeEncodeError بدهد
try:
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
except Exception:
    pass

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCHEMA_PATH = os.path.join(ROOT, "docs", "modem-profile", "netsanj.modem-profile.schema.json")
PROFILES_DIR = os.path.join(ROOT, "profiles", "modems")
INVALID_DIR = os.path.join(ROOT, "tests", "NetSanj.Tests", "fixtures", "invalid")

# ایرادهایی که JSON Schema نمی‌بیند و فقط «اعتبارسنج معنایی» C# می‌گیرد
# (بند ۴ گزارش بازبینی) — تست‌های C# رد شدنشان را تضمین می‌کنند
SEMANTIC_ONLY = {
    "public-host.json",          # سیاست مقصد شبکه — نشانی عمومی
    "duplicate-step-ids.json",   # یکتایی شناسه‌ی مراحل ورود
    "capability-mismatch.json",  # قابلیت فعال بدون فرمان متناظر
    "bad-retry-ref.json",        # ارجاع retry به مرحله‌ی ناموجود
}


def main() -> int:
    failures = 0

    with open(SCHEMA_PATH, encoding="utf-8") as f:
        schema = json.load(f)
    Draft7Validator.check_schema(schema)
    print("✓ خود Schema معتبر draft-07 است")
    validator = Draft7Validator(schema)

    # ۲) پروفایل‌های رسمی
    index_path = os.path.join(PROFILES_DIR, "index.json")
    index = None
    if os.path.exists(index_path):
        with open(index_path, encoding="utf-8") as f:
            index = json.load(f)
        if index.get("format") != "netsanj.modem-profile-index" or index.get("formatVersion") != 1:
            print("✗ index.json قالب درست ندارد")
            failures += 1
    else:
        print("✗ index.json در profiles/modems نیست")
        failures += 1

    profile_files = sorted(
        f for f in os.listdir(PROFILES_DIR)
        if f.endswith(".json") and f != "index.json"
    )
    if len(profile_files) < 6:
        print(f"✗ دست‌کم ۶ پروفایل رسمی انتظار می‌رود — {len(profile_files)} پیدا شد")
        failures += 1

    index_by_file = {}
    if index:
        for e in index.get("profiles", []):
            index_by_file[e.get("file", "")] = e

    for name in profile_files:
        path = os.path.join(PROFILES_DIR, name)
        raw = open(path, "rb").read()
        try:
            doc = json.loads(raw.decode("utf-8"))
        except Exception as ex:
            print(f"✗ {name}: JSON نامعتبر — {ex}")
            failures += 1
            continue
        errs = list(validator.iter_errors(doc))
        if errs:
            print(f"✗ {name}: {len(errs)} خطای Schema — اولی: {'/'.join(map(str, errs[0].path))}: {errs[0].message[:120]}")
            failures += 1
            continue
        entry = index_by_file.get(name)
        if index is not None:
            if entry is None:
                print(f"✗ {name}: در index.json ثبت نشده است")
                failures += 1
                continue
            actual = hashlib.sha256(raw).hexdigest()
            if actual != entry.get("sha256", "").lower():
                print(f"✗ {name}: sha256 با index.json نمی‌خواند — فهرست را دوباره بسازید")
                failures += 1
                continue
            if entry.get("id") != doc.get("id"):
                print(f"✗ {name}: شناسه با index.json نمی‌خواند")
                failures += 1
                continue
        print(f"✓ {name} — id={doc.get('id')} version={doc.get('profileVersion')} معتبر")

    # ۳) نمونه‌های نامعتبر
    if os.path.isdir(INVALID_DIR):
        for name in sorted(os.listdir(INVALID_DIR)):
            if not name.endswith(".json"):
                continue
            path = os.path.join(INVALID_DIR, name)
            try:
                doc = json.loads(open(path, encoding="utf-8").read())
            except Exception as ex:
                print(f"✓ {name} (نامعتبر): JSON خراب — {ex.__class__.__name__}")
                continue
            errs = list(validator.iter_errors(doc))
            if errs:
                print(f"✓ {name} (نامعتبر): توسط Schema رد شد")
            elif name in SEMANTIC_ONLY:
                print(f"✓ {name} (نامعتبر): ایراد معنایی — تست‌های C# ردش می‌کنند")
            else:
                print(f"✗ {name}: نمونه‌ی نامعتبر است ولی Schema ردش نکرد و در SEMANTIC_ONLY هم نیست")
                failures += 1
    else:
        print(f"✗ پوشه‌ی نمونه‌های نامعتبر نیست: {INVALID_DIR}")
        failures += 1

    print("─" * 50)
    if failures:
        print(f"✗ {failures} مشکل پیدا شد")
        return 1
    print("✓ همه‌ی بررسی‌های پروفایل‌ها گذشت")
    return 0


if __name__ == "__main__":
    sys.exit(main())
