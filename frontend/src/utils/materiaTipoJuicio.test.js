import { describe, it, expect } from 'vitest'
import { tiposJuicioDisponibles } from './materiaTipoJuicio'

describe('tiposJuicioDisponibles', () => {
  it('Civil incluye Ordinario Civil junto con Hipotecario y Jurisdicción Voluntaria', () => {
    expect(tiposJuicioDisponibles('Civil').map(t => t.valor)).toEqual(
      ['Hipotecario', 'Jurisdiccion Voluntaria', 'Ordinario Civil']
    )
  })

  it('Ordinario Civil no aparece para otra materia', () => {
    expect(tiposJuicioDisponibles('Mercantil').map(t => t.valor)).not.toContain('Ordinario Civil')
    expect(tiposJuicioDisponibles('Familiar').map(t => t.valor)).not.toContain('Ordinario Civil')
    expect(tiposJuicioDisponibles('Arrendamiento').map(t => t.valor)).not.toContain('Ordinario Civil')
  })

  it('sin materia, regresa todas las opciones incluyendo Ordinario Civil', () => {
    expect(tiposJuicioDisponibles(undefined).map(t => t.valor)).toContain('Ordinario Civil')
  })
})
