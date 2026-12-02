import io
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

SKILL = Path(__file__).resolve().parent / "skills" / "bingliao-chat" / "SKILL.md"


def skill_zip():
    data = io.BytesIO()
    with ZipFile(data, "w", ZIP_DEFLATED) as archive:
        entry = ZipInfo("bingliao-chat/SKILL.md")
        archive.writestr(entry, SKILL.read_text(encoding="utf-8"), compress_type=ZIP_DEFLATED)
    return data.getvalue()
