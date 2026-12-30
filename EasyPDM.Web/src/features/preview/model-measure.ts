import { type Camera, type Mesh, type Object3D, type Plane, Raycaster, Triangle, Vector2, Vector3 } from "three"

// Picking points on the model for the 3D view's measuring. Everything here runs once per click, in
// the browser; the server only ever sends the file.

export interface Pick {
  point: Vector3
  normal: Vector3 // of the surface there, in the world
}

// How near a corner or the outline of a cut a click has to be to land on it, in pixels.
const SNAP = 12
// Faces count as parallel within about half a degree.
const PARALLEL = Math.cos((0.5 * Math.PI) / 180)

// The point of the model under the mouse. With a section on, what it cuts away is not there, and a
// click on the cut itself lands in the cutting plane -- on its outline, if that is near.
// A corner on the silhouette is easily missed by a pixel or two, so a click just beside the model
// still counts when there is a corner or an outline to land on.
export function pick(model: Object3D, camera: Camera, mouse: Vector2, size: Vector2, cut: Plane | null): Pick | null {
  const direct = pickAlong(model, camera, mouse, mouse, size, cut)
  if (direct) return direct
  for (let i = 0; i < 8; i++) {
    const beside = new Vector2(SNAP / 2, 0).rotateAround(new Vector2(), (i * Math.PI) / 4).add(mouse)
    const found = pickAlong(model, camera, beside, mouse, size, cut)
    if (found?.snapped) return found
  }
  return null
}

function pickAlong(
  model: Object3D, camera: Camera, aim: Vector2, mouse: Vector2, size: Vector2, cut: Plane | null,
): (Pick & { snapped: boolean }) | null {
  const raycaster = new Raycaster()
  raycaster.setFromCamera(new Vector2((aim.x / size.x) * 2 - 1, 1 - (aim.y / size.y) * 2), camera)
  const hit = raycaster
    .intersectObject(model, true)
    .find((h) => (h.object as Mesh).isMesh && h.object.visible && h.face && (!cut || cut.distanceToPoint(h.point) >= 0))
  if (!hit?.face) return null

  const pixels = (p: Vector3) => {
    const s = p.clone().project(camera)
    return Math.hypot(((s.x + 1) / 2) * size.x - mouse.x, ((1 - s.y) / 2) * size.y - mouse.y)
  }

  // Seeing the inside of a wall means looking through the cut.
  if (cut && hit.object.userData.cap) {
    const point = raycaster.ray.intersectPlane(cut, new Vector3())
    if (!point) return null
    const outline = nearestOnOutline(model, cut, point)
    return outline && pixels(outline.point) <= SNAP
      ? { ...outline, snapped: true }
      : { point, normal: cut.normal.clone(), snapped: false }
  }

  const triangle = corners(hit.object as Mesh, hit.face.a, hit.face.b, hit.face.c)
  const corner = [triangle.a, triangle.b, triangle.c]
    .filter((c) => !cut || cut.distanceToPoint(c) >= 0)
    .sort((a, b) => pixels(a) - pixels(b))[0]
  const snapped = corner !== undefined && pixels(corner) <= SNAP
  return {
    snapped,
    point: snapped ? corner.clone() : hit.point,
    normal: triangle.getNormal(new Vector3()),
  }
}

// The distance between two points and, when they lie on parallel faces, between those faces.
export function measure(a: Pick, b: Pick): { distance: number; faces: number | null } {
  const between = b.point.clone().sub(a.point)
  const faces = Math.abs(a.normal.dot(b.normal)) >= PARALLEL ? Math.abs(between.dot(a.normal)) : null
  const distance = between.length()
  return { distance, faces: faces !== null && faces > distance * 1e-4 ? faces : null }
}

function corners(mesh: Mesh, a: number, b: number, c: number): Triangle {
  const at = (i: number) => mesh.localToWorld(mesh.getVertexPosition(i, new Vector3()))
  return new Triangle(at(a), at(b), at(c))
}

// Where the plane cuts the triangles, the point nearest to the given one, with the normal of the
// wall there: two clicks in a section then give the thickness between the walls.
function nearestOnOutline(model: Object3D, cut: Plane, point: Vector3): Pick | null {
  let best: { at: Vector3; mesh: Mesh; index: [number, number, number] } | null = null
  let bestDistance = Infinity
  const p = [new Vector3(), new Vector3(), new Vector3()]
  const ends = [new Vector3(), new Vector3()]
  const along = new Vector3()
  const candidate = new Vector3()

  model.traverse((object) => {
    const mesh = object as Mesh
    if (!mesh.isMesh || mesh.userData.cap) return
    const { index, attributes } = mesh.geometry
    const count = index ? index.count : attributes.position.count
    // In the mesh's own coordinates, so that only the triangles that are cut are ever converted.
    const local = cut.clone().applyMatrix4(mesh.matrixWorld.clone().invert())
    for (let i = 0; i + 2 < count; i += 3) {
      const corner: [number, number, number] = index ? [index.getX(i), index.getX(i + 1), index.getX(i + 2)] : [i, i + 1, i + 2]
      p.forEach((v, k) => v.fromBufferAttribute(attributes.position, corner[k]))
      const d = p.map((v) => local.distanceToPoint(v))
      let found = 0
      for (let k = 0; k < 3 && found < 2; k++) {
        const next = (k + 1) % 3
        if (d[k] < 0 !== d[next] < 0) ends[found++].lerpVectors(p[k], p[next], d[k] / (d[k] - d[next]))
      }
      if (found < 2) continue
      mesh.localToWorld(ends[0])
      mesh.localToWorld(ends[1])
      along.subVectors(ends[1], ends[0])
      const length = along.lengthSq()
      const t = length === 0 ? 0 : Math.min(1, Math.max(0, candidate.subVectors(point, ends[0]).dot(along) / length))
      candidate.copy(ends[0]).addScaledVector(along, t)
      const distance = candidate.distanceToSquared(point)
      if (distance < bestDistance) {
        bestDistance = distance
        best = { at: candidate.clone(), mesh, index: corner }
      }
    }
  })
  const found = best as { at: Vector3; mesh: Mesh; index: [number, number, number] } | null
  return found && { point: found.at, normal: corners(found.mesh, ...found.index).getNormal(new Vector3()) }
}
