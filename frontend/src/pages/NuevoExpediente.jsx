import { useState, useEffect } from 'react'
import { useNavigate } from 'react-router-dom'
import { ArrowLeft } from 'lucide-react'
import Topbar from '../components/Topbar'
import ComboboxCatalogo from '../components/ComboboxCatalogo'
import SelectorBancoOParticular from '../components/SelectorBancoOParticular'
import Select from '../components/Select'
import { SIN_SELECCION } from '../components/desplegable'
import ModalAgregarCatalogo from '../components/ModalAgregarCatalogo'
import { createExpediente } from '../services/expedientes'
import { getBancos, getUsuarios, getSedes, getJuzgados, crearSede, crearJuzgado, crearBanco } from '../services/catalogos'
import { getUsuario } from '../services/auth'
import { OPCIONES_MATERIA, tiposJuicioDisponibles } from '../utils/materiaTipoJuicio'
import { useTituloPagina } from '../hooks/useTituloPagina'

const PRIORIDADES = [
  { valor: 0, etiqueta: 'Normal' },
  { valor: 1, etiqueta: 'Prioritario' },
  { valor: 2, etiqueta: 'Urgente' },
]

const labelClass = "block text-xs font-medium uppercase tracking-widest text-muted-foreground mb-1.5"
const inputBase = "w-full bg-input-background text-foreground text-sm px-3 py-2 rounded transition"

function NuevoExpediente() {
  useTituloPagina('Nuevo expediente')
  const navigate = useNavigate()

  const [bancos, setBancos] = useState([])
  const [usuarios, setUsuarios] = useState([])
  const [sedes, setSedes] = useState([])
  const [juzgados, setJuzgados] = useState([])
  const [cargandoCatalogos, setCargandoCatalogos] = useState(true)
  const [modalAgregar, setModalAgregar] = useState(null) // 'sede' | 'juzgado' | 'banco' | null

  const usuarioActual = getUsuario()
  const esAdmin = usuarioActual?.nivelAcceso === 'Administrativo' || usuarioActual?.nivelAcceso === 'Superior'

  // DJ-112: default Hermosillo -- la mayoría de los expedientes provienen de
  // ahí, el litigante siempre puede cambiarlo.
  const [form, setForm] = useState({
    numeroExpediente: '',
    parteDemandada: '',
    banco: '',
    modoParteActora: 'banco', // 'banco' | 'particular'
    parteActoraParticular: '',
    sede: 'Hermosillo',
    juzgado: '',
    materia: '',
    tipoJuicio: '',
    prioridad: 0,
    usuarioAsignadoId: '',
    notas: '',
  })

  const [errores, setErrores] = useState({})
  const [errorGeneral, setErrorGeneral] = useState('')
  const [guardando, setGuardando] = useState(false)

  async function cargarCatalogos() {
    try {
      const [dataBancos, dataUsuarios, dataSedes] = await Promise.all([
        getBancos(),
        getUsuarios(),
        getSedes(),
      ])
      setBancos(dataBancos)
      setUsuarios(dataUsuarios)
      setSedes(dataSedes)
    } catch {
      setErrorGeneral('No se pudieron cargar los catálogos')
    } finally {
      setCargandoCatalogos(false)
    }
  }

  async function cargarJuzgadosDeSede(nombreSede, materia, tipoJuicio) {
    const sede = sedes.find(s => s.nombre === nombreSede)
    if (!sede) {
      setJuzgados([])
      return
    }
    try {
      const data = await getJuzgados(sede.id, materia, tipoJuicio)
      setJuzgados(data)
      setForm(prev => {
        const sigueSiendoValido = data.some(j => j.nombre === prev.juzgado)
        return sigueSiendoValido ? prev : { ...prev, juzgado: '' }
      })
    } catch {
      setJuzgados([])
    }
  }

  useEffect(() => {
    cargarCatalogos()
  }, [])

  // DJ-87/DJ-122: el catálogo de Juzgado depende de Sede + Materia (y, dentro
  // de Mercantil, de TipoJuicio -- Oral Mercantil vs. Ordinario/Especial
  // Mercantil) -- se recarga cada vez que cualquiera cambia, y si el Juzgado
  // ya elegido no sigue en la lista filtrada, se limpia (mismo criterio que
  // Materia -> TipoJuicio, DJ-82).
  useEffect(() => {
    cargarJuzgadosDeSede(form.sede, form.materia, form.tipoJuicio)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [form.sede, form.materia, form.tipoJuicio, sedes])

  function handleChange(e) {
    cambiarCampo(e.target.name, e.target.value)
  }

  function cambiarCampo(name, value) {
    setForm(prev => {
      if (name === 'materia') {
        // Si el tipo de juicio ya elegido no aplica a la nueva materia, se limpia
        // (DJ-82) — evita dejar guardada una combinación inconsistente
        const opcionesValidas = tiposJuicioDisponibles(value).map(t => t.valor)
        const tipoJuicioSigueValido = opcionesValidas.includes(prev.tipoJuicio)
        return { ...prev, materia: value, tipoJuicio: tipoJuicioSigueValido ? prev.tipoJuicio : '' }
      }
      return { ...prev, [name]: value }
    })
  }

  async function handleAgregarSede(nombre) {
    const nueva = await crearSede(nombre)
    setSedes(prev => [...prev, nueva])
    setForm(prev => ({ ...prev, sede: nueva.nombre }))
    setModalAgregar(null)
  }

  async function handleAgregarJuzgado(nombre) {
    const sede = sedes.find(s => s.nombre === form.sede)
    if (!sede) return
    const nuevo = await crearJuzgado(nombre, sede.id)
    setJuzgados(prev => [...prev, nuevo])
    setForm(prev => ({ ...prev, juzgado: nuevo.nombre }))
    setModalAgregar(null)
  }

  async function handleAgregarBanco(nombre) {
    const nuevo = await crearBanco(nombre)
    setBancos(prev => [...prev, nuevo])
    setForm(prev => ({ ...prev, banco: nuevo.nombre, modoParteActora: 'banco' }))
    setModalAgregar(null)
  }

  async function handleSubmit(e) {
    e.preventDefault()
    setErrores({})
    setErrorGeneral('')

    const erroresLocales = {}
    if (!form.numeroExpediente.trim()) {
      erroresLocales.numeroExpediente = 'El número de expediente es obligatorio'
    }
    if (!form.parteDemandada.trim()) {
      erroresLocales.parteDemandada = 'La parte demandada es obligatoria'
    }
    if (Object.keys(erroresLocales).length > 0) {
      setErrores(erroresLocales)
      return
    }

    setGuardando(true)
    try {
      const payload = {
        numeroExpediente: form.numeroExpediente.trim(),
        parteDemandada: form.parteDemandada.trim(),
        bancoId: form.modoParteActora === 'banco' ? (bancos.find(b => b.nombre === form.banco)?.id ?? null) : null,
        parteActoraParticular: form.modoParteActora === 'particular' ? (form.parteActoraParticular.trim() || null) : null,
        sede: form.sede || null,
        juzgado: form.juzgado || null,
        materia: form.materia || null,
        tipoJuicio: form.tipoJuicio || null,
        prioridad: Number(form.prioridad),
        usuarioAsignadoId: form.usuarioAsignadoId ? Number(form.usuarioAsignadoId) : null,
        notas: form.notas || null,
      }

      const expedienteCreado = await createExpediente(payload)
      navigate(`/expedientes/${expedienteCreado.id}`)
    } catch (err) {
      if (err.response?.status === 400 && err.response.data) {
        const erroresBackend = {}
        for (const [campo, mensajes] of Object.entries(err.response.data.errors ?? err.response.data)) {
          const campoNormalizado = campo.charAt(0).toLowerCase() + campo.slice(1)
          erroresBackend[campoNormalizado] = Array.isArray(mensajes) ? mensajes[0] : mensajes
        }
        setErrores(erroresBackend)
      } else {
        setErrorGeneral('No se pudo crear el expediente. Intenta de nuevo.')
      }
    } finally {
      setGuardando(false)
    }
  }

  return (
    <div className="min-h-screen bg-background">
      <Topbar />

      <main id="contenido" tabIndex={-1} className="focus:outline-none max-w-screen-xl mx-auto px-6 py-8 max-w-3xl">
        <button
          onClick={() => navigate('/expedientes')}
          className="text-sm text-accent-strong hover:underline mb-6 flex items-center gap-1.5"
        >
          <ArrowLeft size={14} />
          Volver a expedientes
        </button>

        <h1 className="text-2xl text-foreground mb-6" style={{ fontFamily: "'Playfair Display', serif" }}>
          Nuevo expediente
        </h1>

        {errorGeneral && (
          <div className="mb-4 bg-red-50 border border-red-200 text-red-600 text-sm rounded-md px-3 py-2">
            {errorGeneral}
          </div>
        )}

        <form onSubmit={handleSubmit} className="bg-card border border-border rounded-lg p-6">
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">

            <div>
              <label htmlFor="nuevo-exp-numero-de-expediente" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>
                Número de expediente *
              </label>
              <input id="nuevo-exp-numero-de-expediente"
                type="text"
                name="numeroExpediente"
                value={form.numeroExpediente}
                onChange={handleChange}
                placeholder="Ej. 673/2019"
                className={`${inputBase} ${errores.numeroExpediente ? 'ring-1 ring-red-400' : ''}`}
              />
              {errores.numeroExpediente && (
                <p className="text-xs text-red-500 mt-1">{errores.numeroExpediente}</p>
              )}
            </div>

            <div>
              <label htmlFor="nuevo-exp-parte-demandada" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>
                Parte demandada *
              </label>
              <input id="nuevo-exp-parte-demandada"
                type="text"
                name="parteDemandada"
                value={form.parteDemandada}
                onChange={handleChange}
                placeholder="Nombre completo"
                className={`${inputBase} ${errores.parteDemandada ? 'ring-1 ring-red-400' : ''}`}
              />
              {errores.parteDemandada && (
                <p className="text-xs text-red-500 mt-1">{errores.parteDemandada}</p>
              )}
            </div>

            <div>
              <ComboboxCatalogo
                label="Sede"
                value={form.sede}
                onChange={valor => setForm(prev => ({ ...prev, sede: valor }))}
                opciones={sedes.map(s => s.nombre)}
                placeholder="Municipio..."
                disabled={cargandoCatalogos}
                onAgregarNuevo={esAdmin ? () => setModalAgregar('sede') : undefined}
                textoAgregarNuevo="+ Agregar sede nueva"
              />
            </div>

            <div>
              <label id="nuevo-exp-materia-label" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Materia</label>
              <Select
                value={form.materia}
                onChange={valor => cambiarCampo('materia', valor)}
                opciones={OPCIONES_MATERIA}
                aria-labelledby="nuevo-exp-materia-label"
              />
            </div>

            <div>
              <label id="nuevo-exp-tipo-de-juicio-label" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Tipo de juicio</label>
              <Select
                value={form.tipoJuicio}
                onChange={valor => cambiarCampo('tipoJuicio', valor)}
                opciones={[SIN_SELECCION, ...tiposJuicioDisponibles(form.materia).map(t => ({ valor: t.valor, etiqueta: t.etiqueta }))]}
                aria-labelledby="nuevo-exp-tipo-de-juicio-label"
              />
            </div>

            <div>
              <ComboboxCatalogo
                label="Juzgado"
                value={form.juzgado}
                onChange={valor => setForm(prev => ({ ...prev, juzgado: valor }))}
                opciones={juzgados.map(j => j.nombre)}
                placeholder={form.sede ? 'Juzgado...' : 'Elige primero una Sede'}
                disabled={cargandoCatalogos || !form.sede}
                onAgregarNuevo={esAdmin && form.sede ? () => setModalAgregar('juzgado') : undefined}
                textoAgregarNuevo="+ Agregar juzgado nuevo"
              />
            </div>

            <div>
              <SelectorBancoOParticular
                modo={form.modoParteActora}
                onCambiarModo={modo => setForm(prev => ({ ...prev, modoParteActora: modo }))}
                banco={form.banco}
                onCambiarBanco={valor => setForm(prev => ({ ...prev, banco: valor }))}
                bancosOpciones={bancos.map(b => b.nombre)}
                onAgregarBanco={() => setModalAgregar('banco')}
                parteActoraParticular={form.parteActoraParticular}
                onCambiarParteActoraParticular={valor => setForm(prev => ({ ...prev, parteActoraParticular: valor }))}
                disabled={cargandoCatalogos}
                tipoJuicio={form.tipoJuicio}
              />
            </div>

            <div>
              <label id="nuevo-exp-prioridad-label" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Prioridad</label>
              <Select
                value={form.prioridad}
                onChange={valor => cambiarCampo('prioridad', valor)}
                opciones={PRIORIDADES}
                aria-labelledby="nuevo-exp-prioridad-label"
              />
            </div>

            <div>
              <label id="nuevo-exp-asignado-a-label" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Asignado a</label>
              <Select
                value={form.usuarioAsignadoId}
                onChange={valor => cambiarCampo('usuarioAsignadoId', valor)}
                opciones={[{ valor: '', etiqueta: '— Sin asignar —' }, ...usuarios.map(u => ({ valor: u.id, etiqueta: u.nombre }))]}
                disabled={cargandoCatalogos}
                aria-labelledby="nuevo-exp-asignado-a-label"
              />
            </div>

            <div className="md:col-span-2">
              <label htmlFor="nuevo-exp-notas" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Notas</label>
              <textarea id="nuevo-exp-notas"
                name="notas"
                value={form.notas}
                onChange={handleChange}
                rows={3}
                placeholder="Información adicional relevante..."
                className={inputBase}
              />
            </div>
          </div>

          <div className="flex justify-end gap-3 mt-6 pt-4 border-t border-border">
            <button
              type="button"
              onClick={() => navigate('/expedientes')}
              className="px-4 py-2 text-sm text-muted-foreground hover:text-foreground transition"
            >
              Cancelar
            </button>
            <button
              type="submit"
              disabled={guardando}
              className="bg-accent-strong text-accent-foreground px-5 py-2 rounded text-sm font-medium hover:opacity-90 transition disabled:opacity-50"
            >
              {guardando ? 'Guardando...' : 'Guardar expediente'}
            </button>
          </div>
        </form>

        {modalAgregar === 'sede' && (
          <ModalAgregarCatalogo
            titulo="Agregar sede nueva"
            label="Municipio"
            onGuardar={handleAgregarSede}
            onCancelar={() => setModalAgregar(null)}
          />
        )}
        {modalAgregar === 'juzgado' && (
          <ModalAgregarCatalogo
            titulo={`Agregar juzgado nuevo en ${form.sede}`}
            label="Nombre del juzgado"
            onGuardar={handleAgregarJuzgado}
            onCancelar={() => setModalAgregar(null)}
          />
        )}
        {modalAgregar === 'banco' && (
          <ModalAgregarCatalogo
            titulo="Agregar banco nuevo"
            label="Nombre del banco"
            onGuardar={handleAgregarBanco}
            onCancelar={() => setModalAgregar(null)}
          />
        )}
      </main>
    </div>
  )
}

export default NuevoExpediente