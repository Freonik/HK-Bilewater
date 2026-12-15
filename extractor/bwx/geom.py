"""Pure geometry helpers (no UnityPy): Unity TRS -> 4x4 matrices, 2D decomposition, collider baking,
polygon utilities, bounds.

Conventions
-----------
* A world matrix is a 4x4 nested list (row-major) mapping local -> world, exactly like Unity's
  Transform.localToWorldMatrix (T * R * S, parent @ child).
* 2D work uses the X/Y rows of that matrix (z of local collider points is 0).
"""
import math

IDENTITY = ((1.0, 0.0, 0.0, 0.0), (0.0, 1.0, 0.0, 0.0), (0.0, 0.0, 1.0, 0.0), (0.0, 0.0, 0.0, 1.0))


def _f(v, default=0.0):
    try:
        v = float(v)
    except (TypeError, ValueError):
        return default
    if math.isnan(v) or math.isinf(v):
        return default
    return v


def vec(d, keys="xyz", default=0.0):
    """{'x':..,'y':..} (dict) or object with attributes -> tuple of floats."""
    out = []
    for k in keys:
        if d is None:
            out.append(default)
        elif isinstance(d, dict):
            out.append(_f(d.get(k, default), default))
        else:
            out.append(_f(getattr(d, k, default), default))
    return tuple(out)


def quat_to_mat3(q):
    """Unit quaternion (x, y, z, w) -> 3x3 rotation matrix. A zero quaternion is treated as identity."""
    x, y, z, w = q
    n = x * x + y * y + z * z + w * w
    if n < 1e-12:
        return ((1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0))
    s = 2.0 / n
    xx, yy, zz = x * x * s, y * y * s, z * z * s
    xy, xz, yz = x * y * s, x * z * s, y * z * s
    wx, wy, wz = w * x * s, w * y * s, w * z * s
    return ((1.0 - (yy + zz), xy - wz, xz + wy),
            (xy + wz, 1.0 - (xx + zz), yz - wx),
            (xz - wy, yz + wx, 1.0 - (xx + yy)))


def trs(pos, quat, scale):
    """Local TRS -> 4x4 matrix (T * R * S)."""
    r = quat_to_mat3(quat)
    sx, sy, sz = scale
    return ((r[0][0] * sx, r[0][1] * sy, r[0][2] * sz, pos[0]),
            (r[1][0] * sx, r[1][1] * sy, r[1][2] * sz, pos[1]),
            (r[2][0] * sx, r[2][1] * sy, r[2][2] * sz, pos[2]),
            (0.0, 0.0, 0.0, 1.0))


def matmul(a, b):
    return tuple(tuple(sum(a[i][k] * b[k][j] for k in range(4)) for j in range(4)) for i in range(4))


def apply(m, x, y, z=0.0):
    """Transform a local point -> world (x, y)."""
    return (m[0][0] * x + m[0][1] * y + m[0][2] * z + m[0][3],
            m[1][0] * x + m[1][1] * y + m[1][2] * z + m[1][3])


def apply_all(m, pts):
    return [apply(m, p[0], p[1]) for p in pts]


def position(m):
    """World position (x, y, z) of a matrix."""
    return (m[0][3], m[1][3], m[2][3])


def decompose2d(m):
    """2D part of a world matrix -> (rotation_deg, sx, sy). Reconstructs R(rot) @ diag(sx, sy); a mirror ends up as
    a negative sy (rotation absorbs it). Shear, if any, is lost."""
    a, b, c, d = m[0][0], m[0][1], m[1][0], m[1][1]
    sx = math.hypot(a, c)
    if sx < 1e-12:
        return 0.0, 0.0, math.hypot(b, d)
    rot = math.degrees(math.atan2(c, a))
    sy = (a * d - b * c) / sx
    return rot, sx, sy


def lossy_scale2d(m):
    return math.hypot(m[0][0], m[1][0]), math.hypot(m[0][1], m[1][1])


# ----------------------------------------------------------------------------------------------- colliders
def box_points(offset, size, edge_radius=0.0):
    """Local corners of a BoxCollider2D (counter-clockwise)."""
    hx = abs(size[0]) / 2.0 + max(0.0, edge_radius)
    hy = abs(size[1]) / 2.0 + max(0.0, edge_radius)
    ox, oy = offset
    return [(ox - hx, oy - hy), (ox + hx, oy - hy), (ox + hx, oy + hy), (ox - hx, oy + hy)]


def bake_box(m, offset, size, edge_radius=0.0):
    return apply_all(m, box_points(offset, size, edge_radius))


def bake_polygon_paths(m, offset, paths):
    """PolygonCollider2D m_Points.m_Paths -> list of world point lists (paths with < 3 points dropped)."""
    ox, oy = offset
    out = []
    for path in paths or []:
        pts = [(p[0] + ox, p[1] + oy) for p in path]
        if len(pts) >= 3:
            out.append(apply_all(m, pts))
    return out


def bake_edge(m, offset, points):
    ox, oy = offset
    pts = [(p[0] + ox, p[1] + oy) for p in points or []]
    return apply_all(m, pts) if len(pts) >= 2 else []


def bake_circle(m, offset, radius, segments=16):
    """CircleCollider2D -> world polygon. Like Unity, the circle stays round under non-uniform scale: the radius is
    scaled by the larger axis of the lossy scale."""
    cx, cy = apply(m, offset[0], offset[1])
    sx, sy = lossy_scale2d(m)
    r = abs(radius) * max(sx, sy)
    if r <= 0:
        return []
    return [(cx + r * math.cos(2 * math.pi * i / segments), cy + r * math.sin(2 * math.pi * i / segments))
            for i in range(segments)]


def signed_area(pts):
    a = 0.0
    n = len(pts)
    for i in range(n):
        x0, y0 = pts[i]
        x1, y1 = pts[(i + 1) % n]
        a += x0 * y1 - x1 * y0
    return a / 2.0


def point_in_polygon(x, y, poly):
    inside = False
    n = len(poly)
    j = n - 1
    for i in range(n):
        xi, yi = poly[i]
        xj, yj = poly[j]
        if (yi > y) != (yj > y):
            xc = (xj - xi) * (y - yi) / (yj - yi) + xi
            if x < xc:
                inside = not inside
        j = i
    return inside


def path_inside(inner, outer):
    """True when every vertex of `inner` lies inside `outer` (used to spot holes in multi-path polygons)."""
    return bool(inner) and all(point_in_polygon(x, y, outer) for x, y in inner)


def has_nested_paths(paths):
    for i, a in enumerate(paths):
        for j, b in enumerate(paths):
            if i != j and path_inside(a, b):
                return True
    return False


def close_loop(pts):
    """Closed polyline (first point repeated at the end) for 'edge' output of a loop."""
    if not pts:
        return []
    pts = list(pts)
    if pts[0] != pts[-1]:
        pts.append(pts[0])
    return pts


def is_closed(pts, tol=0.05):
    return len(pts) >= 4 and abs(pts[0][0] - pts[-1][0]) <= tol and abs(pts[0][1] - pts[-1][1]) <= tol


def bbox(pts):
    """(x0, y0, x1, y1) of an iterable of (x, y); None when empty."""
    xs, ys = [], []
    for p in pts:
        xs.append(p[0])
        ys.append(p[1])
    if not xs:
        return None
    return (min(xs), min(ys), max(xs), max(ys))


def union_bbox(a, b):
    if a is None:
        return b
    if b is None:
        return a
    return (min(a[0], b[0]), min(a[1], b[1]), max(a[2], b[2]), max(a[3], b[3]))


def circle_polygon(cx, cy, r, segments=16):
    return [(cx + r * math.cos(2 * math.pi * i / segments), cy + r * math.sin(2 * math.pi * i / segments))
            for i in range(segments)]


def segments_of(pts, closed):
    n = len(pts)
    for i in range(n - 1):
        yield pts[i], pts[i + 1]
    if closed and n >= 3:
        yield pts[-1], pts[0]


def ground_below(x, y, shapes, max_drop=60.0):
    """Highest terrain surface at column x that is at or below y (within max_drop). shapes: iterable of
    (points, closed). Returns the surface y or None."""
    best = None
    for pts, closed in shapes:
        for (x0, y0), (x1, y1) in segments_of(pts, closed):
            if x0 == x1:
                continue
            lo, hi = (x0, x1) if x0 < x1 else (x1, x0)
            if not (lo <= x <= hi):
                continue
            t = (x - x0) / (x1 - x0)
            sy = y0 + t * (y1 - y0)
            if sy <= y + 1e-6 and y - sy <= max_drop and (best is None or sy > best):
                best = sy
    return best


def inside_any(x, y, shapes):
    for pts, closed in shapes:
        if closed and len(pts) >= 3 and point_in_polygon(x, y, pts):
            return True
    return False


def inside_terrain(x, y, polys, loop_groups):
    """Solid test for baked terrain: a closed 'poly' is solid inside; closed edge loops that came from the same
    collider (same path) combine even-odd, like Unity outlines (an outer border loop around a cave is not solid
    inside unless an odd number of that collider's loops contain the point)."""
    for pts in polys:
        if len(pts) >= 3 and point_in_polygon(x, y, pts):
            return True
    for loops in loop_groups:
        n = sum(1 for pts in loops if len(pts) >= 3 and point_in_polygon(x, y, pts))
        if n % 2 == 1:
            return True
    return False
