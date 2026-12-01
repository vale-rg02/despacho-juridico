import { useState, useEffect } from 'react'
import { useParams, useNavigate } from 'react-router-dom'
import { ArrowLeft } from 'lucide-react'
import Topbar from '../components/Topbar'
import ComboboxCatalogo from '../components/ComboboxCatalogo'
import SelectorBancoOParticular from '../components/SelectorBancoOParticular'
import ModalAgregarCatalogo from '../components/ModalAgregarCatalogo'
import Select from '../components/Select'
import { SIN_SELECCION } from '../components/desplegable'
import { getExpedienteById, updateExpediente } from '../services/expedientes'
import { getBancos, getUsuarios, getSedes, getJuzgados, crearSede, crearJuzgado, crearBanco } from '../services/catalogos'
import { getUsuario } from '../services/auth'
import { OPCIONES_MATERIA, tiposJuicioDisponibles } from '../utils/materiaTipoJuicio'
import { useTituloPagina } from '../hooks/useTituloPagina'

const labelClass = "block text-xs font-medium uppercase tracking-widest text-muted-foreground mb-1.5"
const inputBase = "w-full bg-input-background text-foreground text-sm px-3 py-2 rounded transition"

function EditarExpediente() {
  useTituloPagina('Editar expediente')
  const { id } = useParams()
  const navigate = useNavigate()

  const [bancos, setBancos] = useState([])
  const [usuarios, setUsuarios] = useState([])
  const [sedes, setSedes] = useState([])
  const [juzgados, setJuzgados] = useState([])
  const [cargando, setCargando] = useState(true)
  const [modalAgregar, setModalAgregar] = useState(null) // 'sede' | 'juzgado' | 'banco' | null

  const usuarioActual = getUsuario()
  const esAdmin = usuarioActual?.nivelAcceso === 'Administrativo' || usuarioActual?.nivelAcceso === 'Superior'

  const [form, setForm] = useState({
    numeroExpediente: '',
    parteDemandada: '',
    banco: '',
    modoParteActora: 'banco', // 'banco' | 'particular'
    parteActoraParticular: '',
    // DJ-112: sin default aquí (a diferencia de NuevoExpediente) -- un
    // expediente ya existente que aún no tenga Sede migrada se queda vacío,
    // no se le fuerza un valor por el solo hecho de abrir el formulario.
    sede: '',
    juzgado: '',
    materia: '',
    tipoJuicio: '',
    usuarioAsignadoId: '',
    notas: '',
  })

  const [errores, setErrores] = useState({})
  const [errorGeneral, setErrorGeneral] = useState('')
  const [guardando, setGuardando] = useState(false)

  async function cargarDatos() {
    setCargando(true)
    try {
      const [expediente, dataBancos, dataUsuarios, dataSedes] = await Promise.all([
        getExpedienteById(id),
        getBancos(),
        getUsuarios(),
        getSedes(),
      ])

      setForm({
        numeroExpediente: expediente.numeroExpediente ?? '',
        parteDemandada: expediente.parteDemandada ?? '',
        banco: expediente.bancoNombre ?? '',
        modoParteActora: expediente.parteActoraParticular ? 'particular' : 'banco',
        parteActoraParticular: expediente.parteActoraParticular ?? '',
        sede: expediente.sede ?? '',
        juzgado: expediente.juzgado ?? '',
        materia: expediente.materia ?? '',
        tipoJuicio: expediente.tipoJuicio ?? '',
        usuarioAsignadoId: expediente.usuarioAsignadoId ?? '',
        notas: expediente.notas ?? '',
      })

      setBancos(dataBancos)
      setUsuarios(dataUsuarios)
      setSedes(dataSedes)

      // Solo carga las opciones de Juzgado para mostrar en el combobox — a
      // propósito NO limpia el Juzgado ya guardado aunque no calce exacto con
      // el catálogo (frecuente en expedientes viejos todavía sin migrar, ver
      // MigracionSedeJuzgadoService): abrir el formulario de edición no debe
      // borrar silenciosamente un dato histórico que el litigante no tocó.
      const sedeExistente = dataSedes.find(s => s.nombre === (expediente.sede ?? ''))
      if (sedeExistente) {
        try {
          setJuzgados(await getJuzgados(sedeExistente.id, expediente.materia, expediente.tipoJuicio))
        } catch {
          setJuzgados([])
        }
      }
    } catch {
      setErrorGeneral('No se pudo cargar el expediente')
    } finally {
      setCargando(false)
    }
  }

  useEffect(() => {
    cargarDatos()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [id])

  // DJ-87/DJ-122: a diferencia de la carga inicial, un cambio de Sede hecho
  // por el usuario sí limpia el Juzgado si ya no pertenece a la Sede+Materia
  // nueva (mismo criterio que Materia -> TipoJuicio, DJ-82).
  async function handleSedeChange(nombreSede) {
    setForm(prev => ({ ...prev, sede: nombreSede }))

    const sede = sedes.find(s => s.nombre === nombreSede)
    if (!sede) {
      setJuzgados([])
      setForm(prev => ({ ...prev, juzgado: '' }))
      return
    }
    try {
      const data = await getJuzgados(sede.id, form.materia, form.tipoJuicio)
      setJuzgados(data)
      setForm(prev => (data.some(j => j.nombre === prev.juzgado) ? prev : { ...prev, juzgado: '' }))
    } catch {
      setJuzgados([])
    }
  }

  // DJ-82/DJ-122: cambiar Materia limpia Tipo de juicio si ya no aplica
  // (DJ-82), y vuelve a filtrar Juzgado por Sede + Materia + el TipoJuicio que
  // quede vigente, limpiándolo si ya no calza -- mismo criterio "solo en
  // cambios del usuario, no al cargar" que handleSedeChange.
  async function handleMateriaChange(materia) {
    const opcionesValidas = tiposJuicioDisponibles(materia).map(t => t.valor)
    const tipoJuicioSigueValido = opcionesValidas.includes(form.tipoJuicio)
    const tipoJuicioNuevo = tipoJuicioSigueValido ? form.tipoJuicio : ''
    setForm(prev => ({ ...prev, materia, tipoJuicio: tipoJuicioNuevo }))

    const sede = sedes.find(s => s.nombre === form.sede)
    if (!sede) return
    try {
      const data = await getJuzgados(sede.id, materia, tipoJuicioNuevo)
      setJuzgados(data)
      setForm(prev => (data.some(j => j.nombre === prev.juzgado) ? prev : { ...prev, juzgado: '' }))
    } catch {
      setJuzgados([])
    }
  }

  // Dentro de Mercantil, Oral Mercantil tiene juzgado propio distinto del
  // Mercantil tradicional (ver JuzgadosController.GetAll) -- al elegir
  // TipoJuicio se vuelve a filtrar Juzgado con ese dato. Si el valor no
  // cambió (reabrir el desplegable y volver a hacer clic en el mismo), no se
  // toca nada: un expediente ya guardado con la combinación inconsistente
  // (caso real: 571/2023) no debe perder su Juzgado solo por reabrir este
  // campo -- igual que el resto del formulario, que nunca borra un dato
  // histórico sin que el usuario lo cambie de verdad.
  async function handleTipoJuicioChange(tipoJuicio) {
    if (tipoJuicio === form.tipoJuicio) return
    setForm(prev => ({ ...prev, tipoJuicio }))

    const sede = sedes.find(s => s.nombre === form.sede)
    if (!sede) return
    try {
      const data = await getJuzgados(sede.id, form.materia, tipoJuicio)
      setJuzgados(data)
      setForm(prev => (data.some(j => j.nombre === prev.juzgado) ? prev : { ...prev, juzgado: '' }))
    } catch {
      setJuzgados([])
    }
  }

  async function handleAgregarSede(nombre) {
    const nueva = await crearSede(nombre)
    setSedes(prev => [...prev, nueva])
    setJuzgados([]) // sede recién creada, todavía sin juzgados
    setForm(prev => ({ ...prev, sede: nueva.nombre, juzgado: '' }))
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

  function handleChange(e) {
    const { name, value } = e.target
    setForm(prev => ({ ...prev, [name]: value }))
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
        usuarioAsignadoId: form.usuarioAsignadoId ? Number(form.usuarioAsignadoId) : null,
        notas: form.notas || null,
      }

      await updateExpediente(id, payload)
      navigate(`/expedientes/${id}`)
    } catch (err) {
      if (err.response?.status === 400 && err.response.data) {
        const erroresBackend = {}
        for (const [campo, mensajes] of Object.entries(err.response.data.errors ?? err.response.data)) {
          const campoNormalizado = campo.charAt(0).toLowerCase() + campo.slice(1)
          erroresBackend[campoNormalizado] = Array.isArray(mensajes) ? mensajes[0] : mensajes
        }
        setErrores(erroresBackend)
      } else {
        setErrorGeneral('No se pudo guardar el expediente. Intenta de nuevo.')
      }
    } finally {
      setGuardando(false)
    }
  }

  if (cargando) {
    return (
      <div className="min-h-screen bg-background">
        <Topbar />
        <div className="max-w-screen-xl mx-auto px-6 py-8 text-center text-muted-foreground">
          Cargando...
        </div>
      </div>
    )
  }

  return (
    <div className="min-h-screen bg-background">
      <Topbar />

      <main id="contenido" tabIndex={-1} className="focus:outline-none max-w-screen-xl mx-auto px-6 py-8 max-w-3xl">
        <button
          onClick={() => navigate(`/expedientes/${id}`)}
          className="text-sm text-accent-strong hover:underline mb-6 flex items-center gap-1.5"
        >
          <ArrowLeft size={14} />
          Volver al expediente
        </button>

        <h1 className="text-2xl text-foreground mb-6" style={{ fontFamily: "'Playfair Display', serif" }}>
          Editar expediente
        </h1>

        {errorGeneral && (
          <div className="mb-4 bg-red-50 border border-red-200 text-red-600 text-sm rounded-md px-3 py-2">
            {errorGeneral}
          </div>
        )}

        <form onSubmit={handleSubmit} className="bg-card border border-border rounded-lg p-6">
          <div className="grid grid-cols-1 md:grid-cols-2 gap-4">

            <div>
              <label htmlFor="editar-exp-numero-de-expediente" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>
                Número de expediente *
              </label>
              <input id="editar-exp-numero-de-expediente"
                type="text"
                name="numeroExpediente"
                value={form.numeroExpediente}
                onChange={handleChange}
                className={`${inputBase} ${errores.numeroExpediente ? 'ring-1 ring-red-400' : ''}`}
              />
              {errores.numeroExpediente && (
                <p className="text-xs text-red-500 mt-1">{errores.numeroExpediente}</p>
              )}
            </div>

            <div>
              <label htmlFor="editar-exp-parte-demandada" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>
                Parte demandada *
              </label>
              <input id="editar-exp-parte-demandada"
                type="text"
                name="parteDemandada"
                value={form.parteDemandada}
                onChange={handleChange}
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
                onChange={handleSedeChange}
                opciones={sedes.map(s => s.nombre)}
                placeholder="Municipio..."
                onAgregarNuevo={esAdmin ? () => setModalAgregar('sede') : undefined}
                textoAgregarNuevo="+ Agregar sede nueva"
              />
            </div>

            <div>
              <label id="editar-exp-materia-label" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Materia</label>
              <Select
                value={form.materia}
                onChange={handleMateriaChange}
                opciones={OPCIONES_MATERIA}
                aria-labelledby="editar-exp-materia-label"
              />
            </div>

            <div>
              <label id="editar-exp-tipo-de-juicio-label" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Tipo de juicio</label>
              <Select
                value={form.tipoJuicio}
                onChange={handleTipoJuicioChange}
                opciones={[SIN_SELECCION, ...tiposJuicioDisponibles(form.materia).map(t => ({ valor: t.valor, etiqueta: t.etiqueta }))]}
                aria-labelledby="editar-exp-tipo-de-juicio-label"
              />
            </div>

            <div>
              <ComboboxCatalogo
                label="Juzgado"
                value={form.juzgado}
                onChange={valor => setForm(prev => ({ ...prev, juzgado: valor }))}
                opciones={juzgados.map(j => j.nombre)}
                placeholder={form.sede ? 'Juzgado...' : 'Elige primero una Sede'}
                disabled={!form.sede}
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
                tipoJuicio={form.tipoJuicio}
              />
            </div>

            <div className="md:col-span-2">
              <label id="editar-exp-asignado-a-label" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Asignado a</label>
              <Select
                value={form.usuarioAsignadoId}
                onChange={valor => setForm(prev => ({ ...prev, usuarioAsignadoId: valor }))}
                opciones={[{ valor: '', etiqueta: '— Sin asignar —' }, ...usuarios.map(u => ({ valor: u.id, etiqueta: u.nombre }))]}
                aria-labelledby="editar-exp-asignado-a-label"
              />
            </div>

            <div className="md:col-span-2">
              <label htmlFor="editar-exp-notas" className={labelClass} style={{ fontFamily: "'DM Mono', monospace" }}>Notas</label>
              <textarea id="editar-exp-notas"
                name="notas"
                value={form.notas}
                onChange={handleChange}
                rows={3}
                className={inputBase}
              />
            </div>
          </div>

          <div className="flex justify-end gap-3 mt-6 pt-4 border-t border-border">
            <button
              type="button"
              onClick={() => navigate(`/expedientes/${id}`)}
              className="px-4 py-2 text-sm text-muted-foreground hover:text-foreground transition"
            >
              Cancelar
            </button>
            <button
              type="submit"
              disabled={guardando}
              className="bg-accent-strong text-accent-foreground px-5 py-2 rounded text-sm font-medium hover:opacity-90 transition disabled:opacity-50"
            >
              {guardando ? 'Guardando...' : 'Guardar cambios'}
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

export default EditarExpediente