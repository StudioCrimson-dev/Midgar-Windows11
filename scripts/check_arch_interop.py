"""Verify that a backup written by the Windows app opens in the Arch (Python) app.

Usage: MIDGAR_INTEROP_OUT=/tmp/w.midgar dotnet test --filter BackupIsReadableByArch
       python scripts/check_arch_interop.py /path/to/The-Library /tmp/w.midgar
"""
import sys
import tempfile

sys.path.insert(0, sys.argv[1])
from midgar.store import Store  # noqa: E402

Store.validate_backup(sys.argv[2])
with tempfile.TemporaryDirectory() as d:
    s = Store(f"{d}/library.db")
    s.restore_from(sys.argv[2])
    (book,) = s.list_books()
    assert book.title == "Made on Windows" and book.info_count == 1 and s.get_image(book.cover_id)
    assert s.list_chapters(book.id)[0].content == "Hello"
    s.create_book("still writable")
print("OK: Arch app restored the Windows backup")
