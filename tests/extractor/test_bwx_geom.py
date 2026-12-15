import math

import pytest

from bwx import geom
from bwx.scene_model import Node, SceneGraph


def quat_z(deg):
    a = math.radians(deg) / 2
    return (0.0, 0.0, math.sin(a), math.cos(a))


def quat_y(deg):
    a = math.radians(deg) / 2
    return (0.0, math.sin(a), 0.0, math.cos(a))


def approx_pts(a, b, tol=1e-6):
    assert len(a) == len(b)
    for p, q in zip(a, b):
        assert p[0] == pytest.approx(q[0], abs=tol) and p[1] == pytest.approx(q[1], abs=tol), (a, b)


def graph(*nodes):
    g = SceneGraph("T")
    for n in nodes:
        g.add(n)
    return g.link()


def test_world_transform_parent_chain_rotation_scale():
    # parent at (10, 5) rotated 90deg and scaled 2; child at local (1, 0) -> world (10, 7)
    g = graph(Node("p", "P", pos=(10, 5, 1), quat=quat_z(90), scale=(2, 2, 1)),
              Node("c", "C", parent="p", pos=(1, 0, 0.5)))
    x, y, z = geom.position(g.world("c"))
    assert (x, y) == (pytest.approx(10.0), pytest.approx(7.0))
    assert z == pytest.approx(1.5)
    rot, sx, sy = geom.decompose2d(g.world("c"))
    assert rot == pytest.approx(90.0)
    assert sx == pytest.approx(2.0) and sy == pytest.approx(2.0)


def test_world_transform_three_levels_nonuniform_and_mirror():
    g = graph(Node("a", "A", pos=(0, 0, 0), scale=(-1, 1, 1)),                      # mirrored root
              Node("b", "B", parent="a", pos=(4, 0, 0), quat=quat_z(30), scale=(1, 3, 1)),
              Node("c", "C", parent="b", pos=(0, 1, 0)))
    x, y, _ = geom.position(g.world("c"))
    # b at world (-4, 0); c is local (0,1) scaled y*3 rotated 30deg then mirrored in x
    ex = -(-math.sin(math.radians(30)) * 3) - 4
    ey = math.cos(math.radians(30)) * 3
    assert x == pytest.approx(ex) and y == pytest.approx(ey)
    rot, sx, sy = geom.decompose2d(g.world("b"))
    # mirror shows up as negative determinant
    assert sx * sy < 0


def test_rotation_about_y_180_is_a_mirror():
    g = graph(Node("a", "A", quat=quat_y(180)), Node("b", "B", parent="a", pos=(2, 1, 0)))
    x, y, _ = geom.position(g.world("b"))
    assert x == pytest.approx(-2.0) and y == pytest.approx(1.0)
    assert g.world("b")[0][0] == pytest.approx(-1.0)


def test_world_matrix_cached_and_cycle_safe():
    g = SceneGraph("T")
    g.add(Node("a", "A", parent="b", pos=(1, 0, 0)))
    g.add(Node("b", "B", parent="a", pos=(1, 0, 0)))
    g.link()
    geom.position(g.world("a"))          # must not hang
    assert g.path("a")


def test_box_with_rotation_scale_offset():
    m = geom.trs((5, 5, 0), quat_z(90), (2, 3, 1))
    pts = geom.bake_box(m, (1, 0), (2, 2))
    # local corners (0,-1) (2,-1) (2,1) (0,1); scale -> (0,-3) (4,-3) (4,3) (0,3); rot 90 -> (3,0) (3,4) (-3,4) (-3,0)
    approx_pts(pts, [(8, 5), (8, 9), (2, 9), (2, 5)])


def test_box_edge_radius_grows_box():
    pts = geom.bake_box(geom.IDENTITY, (0, 0), (2, 2), edge_radius=0.5)
    approx_pts(pts, [(-1.5, -1.5), (1.5, -1.5), (1.5, 1.5), (-1.5, 1.5)])


def test_polygon_multipath_and_offset():
    m = geom.trs((10, 0, 0), (0, 0, 0, 1), (1, 2, 1))
    paths = [[(0, 0), (1, 0), (1, 1)], [(5, 5), (6, 5), (6, 6), (5, 6)], [(0, 0), (1, 1)]]   # last: degenerate
    out = geom.bake_polygon_paths(m, (1, 1), paths)
    assert len(out) == 2
    approx_pts(out[0], [(11, 2), (12, 2), (12, 4)])
    approx_pts(out[1], [(16, 12), (17, 12), (17, 14), (16, 14)])


def test_nested_paths_detected():
    outer = [(0, 0), (10, 0), (10, 10), (0, 10)]
    inner = [(2, 2), (4, 2), (4, 4), (2, 4)]
    other = [(20, 0), (22, 0), (22, 2)]
    assert geom.has_nested_paths([outer, inner])
    assert not geom.has_nested_paths([outer, other])


def test_circle_stays_round_under_nonuniform_scale():
    m = geom.trs((1, 2, 0), (0, 0, 0, 1), (2, 0.5, 1))
    pts = geom.bake_circle(m, (1, 0), 1.0, 16)
    assert len(pts) == 16
    cx, cy = 3.0, 2.0                    # offset (1,0) scaled by 2
    for x, y in pts:
        assert math.hypot(x - cx, y - cy) == pytest.approx(2.0)     # radius * max(|sx|, |sy|)


def test_edge_and_closed_loop():
    pts = geom.bake_edge(geom.IDENTITY, (0, 1), [(0, 0), (1, 0), (2, 1)])
    approx_pts(pts, [(0, 1), (1, 1), (2, 2)])
    assert not geom.is_closed(pts)
    loop = geom.close_loop([(0, 0), (1, 0), (1, 1)])
    assert loop[0] == loop[-1] and geom.is_closed(loop)


def test_ground_below_and_inside():
    floor = ([(0, 0), (10, 0), (10, 2), (0, 2)], True)
    slope = ([(0, 5), (10, 10)], False)
    assert geom.ground_below(5, 3, [floor, slope]) == pytest.approx(2.0)
    assert geom.ground_below(5, 9, [floor, slope]) == pytest.approx(7.5)
    assert geom.ground_below(20, 3, [floor]) is None
    assert geom.inside_any(5, 1, [floor]) and not geom.inside_any(5, 3, [floor])


def test_quaternion_zero_is_identity_and_vec_defaults():
    assert geom.quat_to_mat3((0, 0, 0, 0))[0][0] == 1.0
    assert geom.vec({"x": 1, "y": "bad"}, "xyz", 7.0) == (1.0, 7.0, 7.0)
    assert geom.vec(None, "xy") == (0.0, 0.0)
    assert geom.vec({"x": float("nan")}, "x") == (0.0,)


def test_inside_terrain_even_odd_outline_loops():
    # one composite collider (Outlines): solid ring = outer border + cave boundary, plus an island in the cave
    outer = [(0, 0), (100, 0), (100, 50), (0, 50), (0, 0)]
    cave = [(5, 5), (95, 5), (95, 45), (5, 45), (5, 5)]
    island = [(40, 10), (60, 10), (60, 20), (40, 20), (40, 10)]
    loops = [[outer, cave, island]]
    assert geom.inside_terrain(2, 2, [], loops)                      # in the ring: solid
    assert not geom.inside_terrain(10, 10, [], loops)                # in the cave: free
    assert geom.inside_terrain(50, 15, [], loops)                    # in the island: solid
    assert not geom.inside_terrain(200, 10, [], loops)
    assert geom.inside_terrain(5, 5, [[(0, 0), (10, 0), (10, 10)]], [])
