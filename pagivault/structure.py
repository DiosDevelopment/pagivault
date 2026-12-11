"""Read logical structure and resolve page-scoped marked content."""

from dataclasses import dataclass

from pikepdf import Array, Dictionary, Name, String


_END = object()


def ref(obj):
    return obj.objgen if getattr(obj, "is_indirect", False) else None


def label(identifier):
    return f"{identifier[0]} {identifier[1]} R" if identifier else "direct object"


def sequence(value):
    return value if isinstance(value, Array) else ([] if value is None else [value])


def text(value):
    return str(value) if isinstance(value, String) else None


@dataclass(frozen=True)
class Tag:
    identifier: tuple[int, int]
    parent: tuple[int, int]
    type: str
    role: str
    page: int | None
    mcids: tuple[int, ...]
    unsupported: tuple[str, ...]
    alt: str | None
    actual_text: str | None
    language: str | None


class Structure:
    def __init__(self, pdf, limit=20_000):
        self.pdf = pdf
        self.root = pdf.Root.get("/StructTreeRoot")
        self.tags = {}
        self.problems = []
        self.pages = {ref(page.obj): index for index, page in enumerate(pdf.pages)}
        self.parent_tree = {}
        if self.root is None:
            return
        if not isinstance(self.root, Dictionary) or not ref(self.root):
            self.problems.append("Structure tree root must be an indirect dictionary.")
            return
        self._read_parent_tree(self.root.get("/ParentTree"), limit)
        page_keys = {}
        for page in pdf.pages:
            key = page.obj.get("/StructParents")
            if type(key) is int:
                if key in page_keys:
                    self.problems.append(f"Pages share /StructParents {key}.")
                    self.parent_tree.pop(key, None)
                page_keys[key] = ref(page.obj)
        stack = [(self.root, None, iter(sequence(self.root.get("/K"))))]
        processed = 0
        while stack:
            parent, inherited_page, children = stack[-1]
            child = next(children, _END)
            if child is _END:
                stack.pop()
                continue
            processed += 1
            if processed > limit or len(stack) > 128:
                self.problems.append("Structure traversal reached its resource limit.")
                break
            if not isinstance(child, Dictionary) or child.get("/Type") in (Name.MCR, Name.OBJR):
                if ref(parent) == ref(self.root):
                    self.problems.append("Unexpected child of /StructTreeRoot.")
                continue
            identifier = ref(child)
            if identifier is None or identifier in self.tags:
                self.problems.append(f"Repeated, cyclic or direct structure child: {label(identifier)}.")
                continue
            kind = child.get("/S")
            if not isinstance(kind, Name):
                self.problems.append(f"{label(identifier)} has no valid /S name.")
                continue
            if child.get("/Type") not in (None, Name.StructElem):
                self.problems.append(f"{label(identifier)} has an unexpected /Type.")
            if ref(child.get("/P")) != ref(parent):
                self.problems.append(f"{label(identifier)} has an inconsistent /P.")
            page_ref = ref(child.get("/Pg")) if "/Pg" in child else inherited_page
            page = self.pages.get(page_ref)
            if "/Pg" in child and page is None:
                self.problems.append(f"{label(identifier)} has an invalid /Pg.")
            mcids, unsupported = self._marked_content(child, page, limit)
            for issue in unsupported:
                if issue.startswith(("Unresolved", "Invalid")):
                    self.problems.append(f"{label(identifier)}: {issue}")
            role = self._role(kind)
            self.tags[identifier] = Tag(
                identifier, ref(parent), str(kind), role, page, tuple(mcids), tuple(unsupported),
                text(child.get("/Alt")), text(child.get("/ActualText")), text(child.get("/Lang")),
            )
            stack.append((child, page_ref, iter(sequence(child.get("/K")))))

    def _read_parent_tree(self, root, limit):
        if root is None:
            return
        pending, seen, duplicates = [root], set(), set()
        for _ in range(limit):
            if not pending:
                return
            node = pending.pop()
            identifier = ref(node)
            if not isinstance(node, Dictionary) or (identifier and identifier in seen):
                self.problems.append("Invalid or repeated /ParentTree node.")
                continue
            if identifier:
                seen.add(identifier)
            kids, nums = node.get("/Kids"), node.get("/Nums")
            if isinstance(kids, Array) and nums is None and len(kids) + len(pending) <= limit:
                pending.extend(kids)
            elif isinstance(nums, Array) and kids is None and len(nums) % 2 == 0 and len(nums) <= 2 * limit:
                for i in range(0, len(nums), 2):
                    key = nums[i]
                    if type(key) is not int or key < 0:
                        self.problems.append("Invalid /ParentTree key.")
                    elif key in self.parent_tree or key in duplicates:
                        self.problems.append(f"Duplicate /ParentTree key {key}.")
                        duplicates.add(key)
                        self.parent_tree.pop(key, None)
                    else:
                        self.parent_tree[key] = nums[i + 1]
            else:
                self.problems.append("Malformed or oversized /ParentTree node.")
        self.parent_tree.clear()
        self.problems.append("Parent tree traversal reached its resource limit.")

    def _role(self, kind):
        role_map = self.root.get("/RoleMap")
        role = kind
        seen = set()
        while isinstance(role_map, Dictionary) and str(role) in role_map:
            if str(role) in seen or len(seen) >= 128:
                self.problems.append(f"Cyclic or overly deep /RoleMap for {kind}.")
                return str(kind)
            seen.add(str(role))
            role = role_map[str(role)]
            if not isinstance(role, Name):
                self.problems.append(f"Invalid /RoleMap value for {kind}.")
                return str(kind)
        return str(role)

    def _marked_content(self, child, page, limit):
        mcids, unsupported = [], []
        children = sequence(child.get("/K"))
        if len(children) > limit:
            return [], ["Invalid mapping: /K exceeds the inspection limit."]
        for item in children:
            if type(item) is int:
                mcid = item
            elif isinstance(item, Dictionary):
                kind = item.get("/Type")
                if kind == Name.OBJR:
                    unsupported.append("Object references have no supported overlay.")
                    continue
                if kind != Name.MCR:
                    continue
                if "/Stm" in item or "/StmOwn" in item:
                    unsupported.append("Stream-scoped marked content has no supported overlay.")
                    continue
                if "/Pg" in item and self.pages.get(ref(item.get("/Pg"))) != page:
                    unsupported.append("Marked content on a different /Pg has no supported overlay.")
                    continue
                mcid = item.get("/MCID")
            else:
                unsupported.append("Invalid /K item.")
                continue
            if type(mcid) is not int or mcid < 0 or page is None:
                unsupported.append("Unresolved MCID or page reference.")
                continue
            key = self.pdf.pages[page].obj.get("/StructParents")
            owners = self.parent_tree.get(key) if type(key) is int else None
            if (not isinstance(owners, Array) or mcid >= len(owners)
                    or ref(owners[mcid]) != ref(child) or mcid in mcids):
                unsupported.append(f"Unresolved or duplicate MCID {mcid} in /ParentTree.")
                continue
            mcids.append(mcid)
        return mcids, unsupported
