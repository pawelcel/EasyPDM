import { useEffect, useRef, useState } from "react"
import { FlipHorizontal2, Ruler, SquareSplitHorizontal } from "lucide-react"
import {
  AmbientLight,
  BackSide,
  Box3,
  BufferGeometry,
  Color,
  DirectionalLight,
  EdgesGeometry,
  FrontSide,
  HemisphereLight,
  Line,
  LineBasicMaterial,
  LineSegments,
  LoadingManager,
  type Material,
  Mesh,
  MeshBasicMaterial,
  type Object3D,
  PerspectiveCamera,
  Plane,
  Points,
  PointsMaterial,
  Scene,
  type Side,
  Sphere,
  Vector2,
  Vector3,
  WebGLRenderer,
} from "three"
import { DRACOLoader } from "three/examples/jsm/loaders/DRACOLoader.js"
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js"
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js"
import { MeshoptDecoder } from "three/examples/jsm/libs/meshopt_decoder.module.js"

import { Button } from "@/components/ui/button"
import { measure, pick, type Pick } from "@/features/preview/model-measure"
import { useLanguage } from "@/i18n/use-language"
import { formatLength, useMeasureUnit } from "@/lib/measure-unit-setting"

// The model in 3D, turned with the mouse: a GLB the CAD add-on made at upload (attachment role
// "mesh"). The browser never reads the STEP -- tessellating it here is what made the old preview
// cost megabytes of OpenCascade and seconds per item (TECHNICAL.md); the mesh arrives already as
// triangles, quantized and meshopt-compressed when the add-on did that. A Draco-compressed GLB
// (SolidWorks' Extended Reality export can write one) is decoded by the Draco decoder three.js
// ships (bundled by Vite next to this chunk), fetched only when a model actually uses it.
//
// This module is loaded only when someone asks for the 3D view (React.lazy in item-preview-box),
// so three.js is not part of the app's main bundle. It renders on demand -- when the camera moves
// or the box is resized -- not in a loop, so an idle preview costs nothing.
// The model's edges, drawn as lines over its faces, as in the CAD program: where two faces meet at
// more than EDGE_ANGLE degrees. Computed here, once per opened view, from the mesh -- linear in its
// triangles -- and skipped above EDGE_TRIANGLE_LIMIT, where the lines would cost more than they show.
const EDGE_ANGLE = 25
const EDGE_TRIANGLE_LIMIT = 1_500_000

function addEdges(model: Object3D) {
  const meshes: Mesh[] = []
  let triangles = 0
  model.traverse((object) => {
    const mesh = object as Mesh
    if (!mesh.isMesh) return
    meshes.push(mesh)
    const geometry = mesh.geometry
    triangles += (geometry.index ? geometry.index.count : geometry.attributes.position.count) / 3
  })
  if (triangles > EDGE_TRIANGLE_LIMIT) return
  const lineMaterial = new LineBasicMaterial({ color: 0x2b2f36 })
  for (const mesh of meshes) {
    // Faces drawn slightly behind their own edges, so the lines do not flicker through them.
    const materials = Array.isArray(mesh.material) ? mesh.material : [mesh.material]
    for (const m of materials) {
      m.polygonOffset = true
      m.polygonOffsetFactor = 1
      m.polygonOffsetUnits = 1
    }
    mesh.add(new LineSegments(new EdgesGeometry(mesh.geometry, EDGE_ANGLE), lineMaterial))
  }
}

// The section: which way it cuts, by the side of the model one then looks at, and how far in.
type Direction = "side" | "top" | "front"
const NORMALS: Record<Direction, Vector3> = {
  side: new Vector3(-1, 0, 0),
  top: new Vector3(0, -1, 0),
  front: new Vector3(0, 0, -1),
}
interface Section {
  direction: Direction
  position: number // 0..100 of the model's size
  flipped: boolean
}

// What the buttons over the picture may ask of the scene.
interface SceneControl {
  section: (section: Section | null) => void
  measuring: (on: boolean) => void
}

// The cut shows what is behind it: the inside of the walls. Drawn in one flat colour, that looks as
// if the material itself had been cut through, whatever the mesh is like.
function addCaps(model: Object3D): Mesh[] {
  const material = new MeshBasicMaterial({ color: 0xd9822b, side: BackSide })
  const meshes: Mesh[] = []
  model.traverse((object) => {
    if ((object as Mesh).isMesh) meshes.push(object as Mesh)
  })
  return meshes.map((mesh) => {
    const cap = new Mesh(mesh.geometry, material)
    cap.userData.cap = true
    mesh.add(cap)
    return cap
  })
}

function ModelViewer({ url }: { url: string }) {
  const { t, language } = useLanguage()
  const unit = useMeasureUnit()
  const hostRef = useRef<HTMLDivElement>(null)
  const [loaded, setLoaded] = useState(0)
  const [state, setState] = useState<"loading" | "ready" | "error">("loading")
  const control = useRef<SceneControl | null>(null)
  const [measuring, setMeasuring] = useState(false)
  const [section, setSection] = useState<Section | null>(null)
  const [picks, setPicks] = useState(0)
  const [result, setResult] = useState<{ distance: number; faces: number | null } | null>(null)
  const [fromStl, setFromStl] = useState(false)

  useEffect(() => control.current?.section(section), [section, state])
  useEffect(() => control.current?.measuring(measuring), [measuring, state])

  useEffect(() => {
    const host = hostRef.current
    if (!host) return

    // Without WebGL (switched off, or a remote desktop) this throws; out of here it would take the
    // whole page with it.
    let renderer: WebGLRenderer
    try {
      renderer = new WebGLRenderer({ antialias: true, alpha: true })
    } catch {
      setState("error")
      return
    }
    renderer.setPixelRatio(Math.min(window.devicePixelRatio, 2))
    renderer.setSize(host.clientWidth, host.clientHeight)
    host.appendChild(renderer.domElement)

    const scene = new Scene()
    scene.add(new HemisphereLight(new Color(0xffffff), new Color(0x5a5f69), 0.9))
    scene.add(new AmbientLight(0xffffff, 0.15))
    const key = new DirectionalLight(0xffffff, 2.2)
    scene.add(key)

    const camera = new PerspectiveCamera(35, host.clientWidth / Math.max(host.clientHeight, 1), 0.1, 1e7)
    const controls = new OrbitControls(camera, renderer.domElement)
    controls.enableDamping = false

    const render = () => {
      // The light comes from over the viewer's shoulder, a little above and to the left, so the
      // side facing them is lit and neighbouring faces still differ in shade.
      key.position.copy(camera.position).add(camera.up.clone().multiplyScalar(camera.position.distanceTo(controls.target) * 0.5))
      renderer.render(scene, camera)
    }
    controls.addEventListener("change", render)

    const resize = new ResizeObserver(() => {
      const w = host.clientWidth
      const h = host.clientHeight
      if (w === 0 || h === 0) return
      renderer.setSize(w, h)
      camera.aspect = w / h
      camera.updateProjectionMatrix()
      render()
    })
    resize.observe(host)

    let model: Object3D | null = null
    let millimetres = 1000   // in one unit of the file: glTF is in metres
    let cut: Plane | null = null
    let caps: Mesh[] = []
    const sides = new Map<Material, Side>()
    const chosen: Pick[] = []

    // Over the model, never hidden by it.
    // Room for two points from the start: setFromPoints never makes an existing buffer larger.
    const markGeometry = new BufferGeometry().setFromPoints([new Vector3(), new Vector3()])
    const markMaterial = new PointsMaterial({ color: 0x3b82f6, size: 9, sizeAttenuation: false, depthTest: false })
    const lineMaterial = new LineBasicMaterial({ color: 0x3b82f6, depthTest: false })
    const marks = [new Points(markGeometry, markMaterial), new Line(markGeometry, lineMaterial)]
    for (const mark of marks) {
      mark.renderOrder = 1
      mark.frustumCulled = false
      mark.visible = false
      scene.add(mark)
    }
    const showChosen = () => {
      if (chosen.length > 0) markGeometry.setFromPoints([chosen[0].point, chosen[chosen.length - 1].point])
      marks.forEach((mark) => (mark.visible = chosen.length > 0))
      setPicks(chosen.length)
      if (chosen.length === 2) {
        const { distance, faces } = measure(chosen[0], chosen[1])
        setResult({ distance: distance * millimetres, faces: faces === null ? null : faces * millimetres })
      } else setResult(null)
      render()
    }

    // A click measures, a drag turns the model as always.
    let measuringOn = false
    let pressed: Vector2 | null = null
    const press = (e: PointerEvent) => {
      pressed = e.isPrimary && e.button === 0 ? new Vector2(e.clientX, e.clientY) : null
    }
    // Even one that comes back to where it started.
    const move = (e: PointerEvent) => {
      if (pressed && Math.hypot(e.clientX - pressed.x, e.clientY - pressed.y) > 4) pressed = null
    }
    const release = (e: PointerEvent) => {
      const clicked = pressed !== null
      pressed = null
      if (!measuringOn || !model || !clicked) return
      const box = renderer.domElement.getBoundingClientRect()
      const found = pick(model, camera, new Vector2(e.clientX - box.left, e.clientY - box.top), new Vector2(box.width, box.height), cut)
      if (!found) return
      if (chosen.length === 2) chosen.length = 0
      chosen.push(found)
      showChosen()
    }
    renderer.domElement.addEventListener("pointerdown", press)
    renderer.domElement.addEventListener("pointermove", move)
    renderer.domElement.addEventListener("pointerup", release)

    control.current = {
      measuring: (on) => {
        measuringOn = on
        chosen.length = 0
        showChosen()
      },
      section: (next) => {
        if (!model || (!next && !cut)) return
        if (next) {
          const box = new Box3().setFromObject(model)
          const normal = NORMALS[next.direction].clone()
          // From just outside one end to just outside the other.
          const size = box.getSize(new Vector3()).multiplyScalar(1.002)
          const at = box.getCenter(new Vector3()).add(size.multiplyScalar(next.position / 100 - 0.5))
          if (next.flipped) normal.negate()
          cut = new Plane().setFromNormalAndCoplanarPoint(normal, at)
          if (caps.length === 0) caps = addCaps(model)
        } else cut = null
        caps.forEach((cap) => (cap.visible = cut !== null))
        renderer.localClippingEnabled = cut !== null
        model.traverse((object) => {
          const drawn = object as Mesh
          for (const m of Array.isArray(drawn.material) ? drawn.material : drawn.material ? [drawn.material] : []) {
            m.clippingPlanes = cut ? [cut] : null
            if (!drawn.isMesh || drawn.userData.cap) continue
            // The inside of the walls belongs to the caps while there is a cut.
            if (!sides.has(m)) sides.set(m, m.side)
            const side = cut ? FrontSide : sides.get(m)!
            if (m.side !== side) {
              m.side = side
              m.needsUpdate = true
            }
          }
        })
        // A point already chosen may just have been cut away.
        if (chosen.length > 0) {
          chosen.length = 0
          showChosen()
        } else render()
      },
    }

    let disposed = false
    // A GLB may name pictures and buffers by address, and the loader fetches them: a model would make
    // everybody who looks at it call a server of its author's choice. Ours carry everything inside.
    const manager = new LoadingManager()
    manager.setURLModifier((address) => (address === url || /^(blob|data):/.test(address) ? address : "data:,"))
    const loader = new GLTFLoader(manager)
    loader.setMeshoptDecoder(MeshoptDecoder)
    // three.js points DRACOLoader at the decoder it ships, and Vite bundles those files as
    // assets of this chunk; they are fetched only when a model uses Draco.
    const draco = new DRACOLoader()
    loader.setDRACOLoader(draco)
    loader.load(
      url,
      (gltf) => {
        if (disposed) return
        model = gltf.scene
        // An STL has no units; the server passes its numbers on, and CAD programs write millimetres.
        const stl = gltf.asset.generator === "EasyPDM (from STL)"
        if (stl) millimetres = 1
        setFromStl(stl)
        addEdges(model)
        scene.add(model)
        // Fit the camera to the model: an iso-like view from the front right, far enough for its
        // bounding sphere to fill the box, and near/far planes set from its size, so a 2 mm part
        // and a 20 m frame both show sharp and whole.
        const sphere = new Box3().setFromObject(model).getBoundingSphere(new Sphere())
        const radius = Math.max(sphere.radius, 1e-3)
        const distance = radius / Math.sin((camera.fov * Math.PI) / 360)
        camera.position.copy(sphere.center).add(new Vector3(1, 0.8, 1.2).normalize().multiplyScalar(distance))
        camera.near = distance / 100
        camera.far = distance * 100
        camera.updateProjectionMatrix()
        controls.target.copy(sphere.center)
        controls.update()
        setState("ready")
        render()
      },
      (event) => {
        if (!disposed) setLoaded(event.loaded)
      },
      () => {
        if (!disposed) setState("error")
      }
    )

    return () => {
      disposed = true
      control.current = null
      markGeometry.dispose()
      markMaterial.dispose()
      lineMaterial.dispose()
      resize.disconnect()
      controls.dispose()
      draco.dispose()
      model?.traverse((object) => {
        const mesh = object as Mesh & LineSegments
        mesh.geometry?.dispose()
        const materials = Array.isArray(mesh.material) ? mesh.material : mesh.material ? [mesh.material] : []
        materials.forEach((m: Material) => m.dispose())
      })
      renderer.dispose()
      renderer.domElement.remove()
    }
  }, [url])

  const length = (millimetres: number) => formatLength(millimetres, unit, language)

  return (
    <div className="relative h-full w-full">
      <div ref={hostRef} className={`h-full w-full ${measuring ? "cursor-crosshair" : "cursor-grab active:cursor-grabbing"}`} />
      {state === "ready" && (
        <div className="absolute top-2 left-2 flex flex-col items-start gap-1.5">
          <div className="flex gap-1.5">
            <Button size="sm" variant={measuring ? "default" : "secondary"} aria-pressed={measuring} onClick={() => setMeasuring((v) => !v)}>
              <Ruler />
              {t("preview.measure")}
            </Button>
            <Button
              size="sm"
              variant={section ? "default" : "secondary"}
              aria-pressed={section !== null}
              onClick={() => setSection((s) => (s ? null : { direction: "front", position: 50, flipped: false }))}
            >
              <SquareSplitHorizontal />
              {t("preview.section")}
            </Button>
          </div>
          {section && (
            <div className="flex items-center gap-1 rounded-md bg-card/90 p-1 ring-1 ring-foreground/10">
              {(["front", "side", "top"] as const).map((direction) => (
                <Button
                  key={direction}
                  size="sm"
                  variant={section.direction === direction ? "secondary" : "ghost"}
                  onClick={() => setSection({ ...section, direction })}
                >
                  {t(`preview.section.${direction}`)}
                </Button>
              ))}
              <input
                type="range"
                min={0}
                max={100}
                step={0.5}
                value={section.position}
                aria-label={t("preview.section.position")}
                className="w-24"
                onChange={(e) => setSection({ ...section, position: Number(e.target.value) })}
              />
              <Button
                size="icon-sm"
                variant="ghost"
                aria-label={t("preview.section.flip")}
                title={t("preview.section.flip")}
                onClick={() => setSection({ ...section, flipped: !section.flipped })}
              >
                <FlipHorizontal2 />
              </Button>
            </div>
          )}
        </div>
      )}
      {state === "ready" && measuring && (
        <div className="pointer-events-none absolute bottom-2 left-2 max-w-[60%] max-md:max-w-44 rounded-md bg-card/90 px-2 py-1 text-[12.5px] max-md:text-[11px] ring-1 ring-foreground/10">
          {result ? (
            <>
              <div className="font-medium">{t("preview.measure.distance", { value: length(result.distance) })}</div>
              {result.faces !== null && <div className="font-medium">{t("preview.measure.faces", { value: length(result.faces) })}</div>}
              <div className="text-muted-foreground">{t(fromStl ? "preview.measure.stl" : "preview.measure.approximate")}</div>
            </>
          ) : (
            <span className="text-muted-foreground">{t(picks === 0 ? "preview.measure.first" : "preview.measure.second")}</span>
          )}
        </div>
      )}
      {state !== "ready" && (
        <div className="pointer-events-none absolute inset-0 flex items-center justify-center text-sm text-muted-foreground">
          {state === "error" ? t("preview.meshError") : t("preview.meshLoading", { mb: (loaded / 1048576).toFixed(1) })}
        </div>
      )}
    </div>
  )
}

export default ModelViewer
