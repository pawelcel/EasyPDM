import { useEffect, useRef, useState } from "react"
import {
  AmbientLight,
  Box3,
  Color,
  DirectionalLight,
  EdgesGeometry,
  HemisphereLight,
  LineBasicMaterial,
  LineSegments,
  LoadingManager,
  type Material,
  type Mesh,
  type Object3D,
  PerspectiveCamera,
  Scene,
  Sphere,
  Vector3,
  WebGLRenderer,
} from "three"
import { DRACOLoader } from "three/examples/jsm/loaders/DRACOLoader.js"
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js"
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js"
import { MeshoptDecoder } from "three/examples/jsm/libs/meshopt_decoder.module.js"

import { useLanguage } from "@/i18n/use-language"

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

function ModelViewer({ url }: { url: string }) {
  const { t } = useLanguage()
  const hostRef = useRef<HTMLDivElement>(null)
  const [loaded, setLoaded] = useState(0)
  const [state, setState] = useState<"loading" | "ready" | "error">("loading")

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

  return (
    <div className="relative h-full w-full">
      <div ref={hostRef} className="h-full w-full cursor-grab active:cursor-grabbing" />
      {state !== "ready" && (
        <div className="pointer-events-none absolute inset-0 flex items-center justify-center text-sm text-muted-foreground">
          {state === "error" ? t("preview.meshError") : t("preview.meshLoading", { mb: (loaded / 1048576).toFixed(1) })}
        </div>
      )}
    </div>
  )
}

export default ModelViewer
