// Compartido entre NuevoExpediente.jsx y EditarExpediente.jsx para que no se
// desincronicen entre sí (ya pasó antes con estas mismas listas).

export const MATERIAS = ['Civil', 'Mercantil', 'Familiar', 'Arrendamiento']

// Para el componente Select (compartido por Nuevo y Editar expediente).
export const OPCIONES_MATERIA = [{ valor: '', etiqueta: '— Selecciona —' }, ...MATERIAS.map(m => ({ valor: m, etiqueta: m }))]

export const TIPOS_JUICIO = [
  { valor: 'Hipotecario', etiqueta: 'Hipotecario' },
  { valor: 'Jurisdiccion Voluntaria', etiqueta: 'Jurisdicción Voluntaria' },
  { valor: 'Oral Mercantil', etiqueta: 'Oral Mercantil' },
  // Pedidos por un litigante del despacho (1 de septiembre de 2026) — sin
  // catálogo de etapas propio todavía (ver docs/pendientes-reunion-despacho.md).
  // Un expediente con cualquiera de estos tres no va a poder llevar seguimiento
  // de etapas hasta que se defina su catálogo en DbSeeder.cs.
  { valor: 'Especial Mercantil', etiqueta: 'Especial Mercantil' },
  { valor: 'Ordinario Mercantil', etiqueta: 'Ordinario Mercantil' },
  { valor: 'Ordinario Civil', etiqueta: 'Ordinario Civil' },
  { valor: 'Familiar', etiqueta: 'Familiar' },
  { valor: 'Arrendamiento', etiqueta: 'Arrendamiento' },
]

// DJ-132: tipos de juicio donde, en los datos medidos, casi siempre hay un
// banco de por medio (233 de 246 expedientes activos sin banco ni parte
// actora particular eran de uno de estos dos -- 94.7%). Solo informativo: ver
// SelectorBancoOParticular, que usa esto para un aviso NO bloqueante, nunca
// para exigir el dato ni para tocar expedientes ya existentes.
export const TIPOS_JUICIO_TIPICAMENTE_BANCARIOS = ['Hipotecario', 'Oral Mercantil']

// Tipos de juicio válidos para cada materia (DJ-82): al elegir una Materia, el
// dropdown de Tipo de juicio se filtra a solo estas opciones.
const TIPOS_JUICIO_POR_MATERIA = {
  Civil: ['Hipotecario', 'Jurisdiccion Voluntaria', 'Ordinario Civil'],
  Mercantil: ['Oral Mercantil', 'Especial Mercantil', 'Ordinario Mercantil'],
  Familiar: ['Familiar'],
  Arrendamiento: ['Arrendamiento'],
}

// Sin materia seleccionada se muestran todas las opciones (no se fuerza un orden
// de captura); con materia seleccionada, solo las que le correspondan.
export function tiposJuicioDisponibles(materia) {
  if (!materia) return TIPOS_JUICIO
  const permitidos = TIPOS_JUICIO_POR_MATERIA[materia] ?? []
  return TIPOS_JUICIO.filter(t => permitidos.includes(t.valor))
}
