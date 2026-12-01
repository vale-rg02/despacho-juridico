import { describe, it, expect, vi, beforeEach } from 'vitest'
import { render, screen, fireEvent, waitFor } from '@testing-library/react'
import { MemoryRouter } from 'react-router-dom'
import EditarExpediente from './EditarExpediente'
import { AcuerdosNoVistosProvider } from '../context/AcuerdosNoVistosContext'
import { getExpedienteById, updateExpediente } from '../services/expedientes'
import { getBancos, getUsuarios, getSedes, getJuzgados } from '../services/catalogos'
import { getUsuario } from '../services/auth'

vi.mock('../services/expedientes')
vi.mock('../services/catalogos')
vi.mock('../services/auth')
vi.mock('react-router-dom', async () => {
  const actual = await vi.importActual('react-router-dom')
  return { ...actual, useNavigate: () => vi.fn(), useParams: () => ({ id: '5' }) }
})

// Caso real que motivó este filtro (reporte de Mario, 25 nov 2026, expediente
// 571/2023): dentro de Materia=Mercantil, "1ro Mercantil Hermosillo" (sin
// "Oral") y "1ro Oral Mercantil Hermosillo" aparecían juntos en el combobox
// de Juzgado sin importar el TipoJuicio ya elegido -- JuzgadosController.GetAll
// ahora afina por TipoJuicio también (ver JuzgadosFiltradoPorMateriaTests.cs
// en el backend). Aquí se cubre que EditarExpediente use ese tercer parámetro
// correctamente y, sobre todo, que no borre en silencio el Juzgado de un
// expediente ya guardado con la combinación inconsistente.
describe('EditarExpediente - Juzgado filtrado también por TipoJuicio', () => {
  const sedesDisponibles = [{ id: 1, nombre: 'Hermosillo' }]

  const expedienteOralMalCapturado = {
    id: 5,
    numeroExpediente: '571/2023',
    parteDemandada: 'Demandado de prueba',
    bancoNombre: null,
    parteActoraParticular: null,
    sede: 'Hermosillo',
    juzgado: '1ro Mercantil Hermosillo',
    materia: 'Mercantil',
    tipoJuicio: 'Oral Mercantil',
    usuarioAsignadoId: null,
    notas: '',
  }

  beforeEach(() => {
    vi.clearAllMocks()
    getUsuario.mockReturnValue({ id: 1, nivelAcceso: 'Estandar' })
    getBancos.mockResolvedValue([])
    getUsuarios.mockResolvedValue([])
    getSedes.mockResolvedValue(sedesDisponibles)
    updateExpediente.mockResolvedValue({ id: 5 })
  })

  function renderPagina() {
    return render(
      <MemoryRouter>
        <AcuerdosNoVistosProvider>
          <EditarExpediente />
        </AcuerdosNoVistosProvider>
      </MemoryRouter>
    )
  }

  it('al cargar, pide los juzgados con el tipoJuicio ya guardado en el expediente', async () => {
    getExpedienteById.mockResolvedValue(expedienteOralMalCapturado)
    getJuzgados.mockResolvedValue([{ id: 1, nombre: '1ro Mercantil Hermosillo' }])

    renderPagina()

    await waitFor(() => expect(getJuzgados).toHaveBeenCalledWith(1, 'Mercantil', 'Oral Mercantil'))
  })

  it('al cargar un expediente con la combinación inconsistente, muestra su Juzgado guardado aunque no esté en la lista filtrada', async () => {
    getExpedienteById.mockResolvedValue(expedienteOralMalCapturado)
    // Simula el filtro ya corregido: solo los juzgados Oral Mercantil, sin el
    // "1ro Mercantil Hermosillo" que el expediente ya tiene guardado.
    getJuzgados.mockResolvedValue([{ id: 2, nombre: '1ro Oral Mercantil Hermosillo' }])

    renderPagina()

    expect(await screen.findByDisplayValue('1ro Mercantil Hermosillo')).toBeInTheDocument()
  })

  it('reabrir Tipo de juicio y elegir el mismo valor no borra el Juzgado ya guardado', async () => {
    getExpedienteById.mockResolvedValue(expedienteOralMalCapturado)
    getJuzgados.mockResolvedValue([{ id: 2, nombre: '1ro Oral Mercantil Hermosillo' }])

    renderPagina()
    await screen.findByDisplayValue('1ro Mercantil Hermosillo')
    getJuzgados.mockClear()

    const tipoJuicioCombo = screen.getAllByRole('combobox').find(el =>
      el.getAttribute('aria-labelledby') === 'editar-exp-tipo-de-juicio-label')
    fireEvent.click(tipoJuicioCombo)
    fireEvent.click(screen.getByRole('option', { name: 'Oral Mercantil' }))

    // No se volvió a pedir el catálogo (el valor no cambió) y el Juzgado
    // sigue mostrando el dato histórico, no se limpió.
    expect(getJuzgados).not.toHaveBeenCalled()
    expect(screen.getByDisplayValue('1ro Mercantil Hermosillo')).toBeInTheDocument()
  })

  it('elegir un Tipo de juicio distinto sí vuelve a filtrar y limpia el Juzgado si ya no corresponde', async () => {
    getExpedienteById.mockResolvedValue(expedienteOralMalCapturado)
    getJuzgados.mockResolvedValueOnce([{ id: 2, nombre: '1ro Oral Mercantil Hermosillo' }])

    renderPagina()
    await screen.findByDisplayValue('1ro Mercantil Hermosillo')

    getJuzgados.mockResolvedValueOnce([{ id: 3, nombre: '2do Mercantil Hermosillo' }])
    const tipoJuicioCombo = screen.getAllByRole('combobox').find(el =>
      el.getAttribute('aria-labelledby') === 'editar-exp-tipo-de-juicio-label')
    fireEvent.click(tipoJuicioCombo)
    fireEvent.click(screen.getByRole('option', { name: 'Ordinario Mercantil' }))

    await waitFor(() => expect(getJuzgados).toHaveBeenCalledWith(1, 'Mercantil', 'Ordinario Mercantil'))
    await waitFor(() => expect(screen.queryByDisplayValue('1ro Mercantil Hermosillo')).not.toBeInTheDocument())
  })
})
