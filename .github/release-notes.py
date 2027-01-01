import re
import xml.etree.ElementTree as ET

manifest = ET.parse("src/Nagi.WinUI/Package.appxmanifest")
version = manifest.find("{*}Identity").get("Version").removesuffix(".0")
strings = ET.parse("src/Nagi.Presentation/Resources/Strings.resx")
notes = {
    item.get("name"): item.findtext("value")
    for item in strings.findall("data")
    if re.fullmatch(r"Release_\d+_\d+_\d+_\w+", item.get("name"))
}

sections = []
for heading in ("New", "Improved", "Fixed"):
    key = f"Release_{version.replace('.', '_')}_{heading}"
    if key in notes:
        changes = notes.pop(key).strip().splitlines()
        if not changes or any(not line.strip() for line in changes):
            raise SystemExit(f"Empty change in {key}")
        sections.append(f"### {heading}\n\n" + "\n".join(f"- {line}" for line in changes))

if notes or not sections:
    raise SystemExit(f"Keep only release notes for {version}. Unexpected keys: {list(notes)}")
print("\n\n".join(sections))
