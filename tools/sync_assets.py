#!/usr/bin/env python3
"""
Копіює 3D-моделі (.glb) і шрифт із game/ у APK-проєкт (android/app/src/main/assets)
та створює filelist.txt - перелік файлів, який гра читає на Android
(AAssetManager не вміє "показувати папку", а C# потрібно знати, які моделі є).
Запускається автоматично з build_apk.sh.
"""
import os, shutil, sys

root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
src_assets = os.path.join(root, "game", "assets")
src_fonts = os.path.join(root, "game", "fonts")
dst = os.path.join(root, "android", "app", "src", "main", "assets")

if not os.path.isdir(src_assets):
    sys.exit("Не знайдено game/assets - модель-файли відсутні.")

shutil.rmtree(dst, ignore_errors=True)
os.makedirs(os.path.join(dst, "fonts"), exist_ok=True)

files = []
for name in sorted(os.listdir(src_assets)):
    if name.lower().endswith((".glb", ".gltf", ".png", ".jpg", ".json")):
        shutil.copy2(os.path.join(src_assets, name), os.path.join(dst, name))
        files.append(name)

if os.path.isdir(src_fonts):
    for name in sorted(os.listdir(src_fonts)):
        if name.lower().endswith((".ttf", ".otf")):
            shutil.copy2(os.path.join(src_fonts, name), os.path.join(dst, "fonts", name))
            files.append("fonts/" + name)

with open(os.path.join(dst, "filelist.txt"), "w", encoding="utf-8", newline="\n") as f:
    f.write("\n".join(files) + "\n")

total = sum(os.path.getsize(os.path.join(dst, p)) for p in files)
print(f"assets: {len(files)} файлів, {total/1048576:.1f} МБ -> {dst}")
