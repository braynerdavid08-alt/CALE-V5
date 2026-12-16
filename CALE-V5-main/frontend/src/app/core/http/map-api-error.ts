import { HttpErrorResponse } from '@angular/common/http';
import { extractTraceId } from './observability.interceptor';

const messages: Record<string, string> = {
  invalid_credentials: 'Correo o contraseña incorrectos.',
  email_taken: 'Ese correo ya está registrado. Inicia sesión o recupera tu acceso.',
  email_pending_confirmation:
    'Ese correo ya tiene una cuenta pendiente. Te llevamos a verificar el código (puedes reenviarlo).',
  invalid_email: 'El correo no es válido.',
  email_not_public: 'Usa un correo real (Gmail, Outlook, institucional, etc.).',
  email_not_confirmed: 'Debes confirmar tu correo con el código que te enviamos.',
  email_already_confirmed: 'Ese correo ya está confirmado. Puedes iniciar sesión.',
  invalid_confirmation_code: 'El código de verificación no es correcto.',
  confirmation_expired: 'El código expiró. Solicita uno nuevo.',
  email_send_failed:
    'Tu cuenta quedó creada, pero no pudimos enviar el correo. Abre verificación y pulsa reenviar código.',
  email_delivery_misconfigured:
    'El envío de correo no está disponible en el servidor. Intenta más tarde o escribe a soporte.',
  invalid_name: 'El nombre es obligatorio.',
  weak_password: 'La contraseña debe tener al menos 8 caracteres.',
  user_inactive: 'Tu cuenta está inactiva.',
  unauthorized: 'Necesitas iniciar sesión.',
  user_not_found: 'Usuario no encontrado.',
  student_not_found: 'Estudiante no encontrado.',
  invalid_student: 'El estudiante no pertenece a tu escuela.',
  cannot_deactivate_self: 'No puedes desactivar tu propia cuenta.',
  account_suspended: 'Tu cuenta está suspendida. Escribe al correo de contacto de Luz Verde para solicitar la revisión.',
  suspension_reason_required: 'Explica el motivo de la suspensión (10 a 500 caracteres).',
  suspension_evidence_too_long: 'La evidencia admite hasta 1000 caracteres.',
  suspension_duration_invalid: 'La duración debe estar entre 1 y 3650 días.',
  legal_consent_required: 'Marca cada casilla de los documentos legales para continuar.',
  legal_version_locked: 'Una versión publicada no se puede editar. Crea una versión nueva.',
  legal_version_exists: 'Ya existe esa versión para este documento.',
  legal_document_unpublished: 'Este documento aún no está publicado.',
  legal_document_unknown: 'Documento legal no encontrado.',
  birth_date_required: 'Indica tu fecha de nacimiento.',
  birth_date_invalid: 'La fecha de nacimiento no es válida.',
  age_already_declared: 'Tu fecha de nacimiento ya está registrada. Si hay un error, escríbenos por Solicitudes.',
  age_not_declared: 'Primero indica tu fecha de nacimiento.',
  guardian_required: 'Como eres menor de edad, escribe el nombre completo de tu madre, padre o tutor legal.',
  guardian_relationship_invalid: 'Indica si es tu madre, padre o tutor legal.',
  guardian_email_invalid: 'Escribe un correo válido de tu representante legal.',
  guardian_email_same: 'El correo del representante debe ser distinto al tuyo.',
  guardian_already_decided: 'La autorización ya fue decidida.',
  guardian_resend_too_soon: 'Espera unos minutos antes de reenviar el correo.',
  guardian_link_invalid: 'El enlace no es válido o fue reemplazado por uno más reciente.',
  guardian_link_expired: 'El enlace venció. Pide al estudiante que lo envíe de nuevo.',
  guardian_confirmation_required: 'Confirma que eres el representante legal del menor para autorizar.',
  guardian_decision_invalid: 'Decisión no válida.',
  guardian_signature_required: 'Escribe tu nombre completo como firma para autorizar.',
  age_below_minimum: 'Debes tener al menos 16 años para usar Luz Verde.',
  teams_locked: 'Los equipos se eligen antes de iniciar la partida. Pídele al profesor que te cambie.',
  invalid_team: 'Ese equipo no existe en esta partida.',
  steal_own_team: 'Tu equipo tiene el control: no puede robar.',
  steal_taken: 'Otro equipo ya tomó el robo.',
  pqr_kind_invalid: 'Elige el tipo de solicitud.',
  pqr_name_required: 'Escribe tu nombre completo.',
  pqr_email_invalid: 'Escribe un correo válido para enviarte la respuesta.',
  pqr_subject_required: 'Escribe un asunto (5 a 200 caracteres).',
  pqr_message_required: 'Describe tu solicitud (20 a 4000 caracteres).',
  pqr_too_many_open: 'Ya tienes 5 solicitudes abiertas. Espera la respuesta antes de enviar otra.',
  pqr_not_found: 'No encontramos una solicitud con ese código.',
  pqr_status_invalid: 'Estado no válido.',
  pqr_closed: 'Esta solicitud ya está cerrada.',
  pqr_response_required: 'Escribe la respuesta o la justificación (mínimo 10 caracteres).',
  pqr_response_too_long: 'La respuesta admite hasta 4000 caracteres.',
  pqr_already_extended: 'El plazo ya se prorrogó una vez.',
  pqr_extension_reason_required: 'Explica el motivo de la prórroga (mínimo 10 caracteres).',
  membership_admin_only: 'Solo el administrador puede activar la membresía tras verificar el pago.',
  membership_inactive: 'Tu membresía no está activa. Solicita un plan, sube el comprobante y espera la verificación del administrador.',
  invalid_tax_id: 'Escribe un NIT válido con su dígito de verificación, por ejemplo 900123456-8.',
  tax_id_taken: 'Ya hay una escuela registrada con ese NIT. Si es la tuya, inicia sesión o escríbenos.',
  school_already_approved: 'La escuela ya está aprobada.',
  self_rating: 'No puedes calificarte a ti mismo.',
  invalid_stars: 'La calificación va de 1 a 5 estrellas.',
  invalid_instructor: 'Elige un instructor de tu escuela.',
  private_classes_closed: 'Este instructor no está recibiendo solicitudes de clases particulares.',
  private_class_duplicate: 'Ya tienes una solicitud pendiente con este instructor.',
  private_class_limit: 'Ya tienes el máximo de solicitudes pendientes. Espera respuesta o cancela alguna.',
  private_class_closed: 'Esta solicitud ya fue respondida.',
  directory_listing_required: 'Primero activa «Aparecer en el directorio de instructores» en tu perfil.',
  invalid_category: 'Elige la categoría: A2, B1, C1 u Otra.',
  invalid_schedule: 'Cuéntale al instructor qué días y horas te sirven.',
  invalid_message: 'Escribe un mensaje más claro (al menos 10 caracteres).',
  invalid_reply: 'Escribe cómo y cuándo vas a contactar al estudiante.',
  instructor_not_found: 'Instructor no encontrado.',
  private_class_not_found: 'Solicitud no encontrada.',
  catalog_access_denied: 'No tienes acceso al catálogo de preguntas. Tu escuela necesita un plan activo.',
  simulacro_access_denied: 'No puedes usar simulacros sin una escuela con plan activo.',
  school_not_linked: 'No estás vinculado a una escuela. Ve a Perfil → Tu escuela y solicita unirte con el NIT o correo de la escuela.',
  student_not_enrolled: 'Todavía no hay inscripción de este estudiante en la escuela. Pide a la escuela que lo inscriba en Programación.',
  school_not_found: 'No encontramos una escuela con ese NIT o correo.',
  invalid_school_query: 'Indica el NIT o el correo de la escuela (mínimo 3 caracteres).',
  teacher_only: 'Solo los instructores pueden solicitar unirse a una escuela.',
  already_in_school: 'Ya estás vinculado a una escuela.',
  join_request_pending: 'Ya tienes una solicitud pendiente con esa escuela.',
  join_request_closed: 'Esa solicitud ya fue resuelta.',
  too_many_pending_requests: 'Tienes demasiadas solicitudes pendientes. Cancela alguna antes de enviar otra.',
  member_only: 'Solo instructores y estudiantes pueden unirse a una escuela.',
  not_your_invitation: 'Esa invitación no es para tu cuenta.',
  invite_target_unavailable:
    'No hay una cuenta disponible de ese tipo con ese correo. La persona debe registrarse primero y no pertenecer a otra escuela.',
  invitation_pending: 'Ya enviaste una invitación a esa cuenta.',
  already_member: 'Esa cuenta ya pertenece a tu escuela.',
  already_in_other_school: 'Esa cuenta ya está vinculada a otra escuela.',
  email_change_disabled: 'El correo de acceso no se puede cambiar.',
  credentials_not_managed: 'Esta cuenta pertenece a su dueño: no puedes cambiar su contraseña.',
  join_request_not_found: 'Solicitud no encontrada.',
  payment_proof_required: 'Debes adjuntar el comprobante de pago.',
  rejection_reason_required: 'Indica el motivo del rechazo.',
  invalid_plan: 'El plan seleccionado no es válido.',
  no_membership_request: 'No hay solicitud de membresía pendiente.',
  not_a_school: 'La cuenta no es una escuela.',
  seat_limit_reached: 'Se alcanzó el límite de cupos del plan.',
  rating_not_found: 'Valoración no encontrada.',
  internal_error: 'Error interno del servidor.',
  invalid_correct: 'Marca exactamente una respuesta correcta.',
  invalid_options: 'Cada respuesta necesita texto o imagen (mínimo dos).',
  invalid_text: 'Escribe el enunciado de la pregunta.',
  invalid_file: 'La imagen no es válida. Usa jpg, png, gif o webp.',
  file_too_large: 'La imagen debe pesar 5 MB o menos.',
  import_file_too_large: 'El archivo debe pesar 200 MB o menos.',
  presentation_file_too_large: 'El archivo debe pesar 100 MB o menos.',
  empty_bank: 'No hay preguntas activas en ese banco.',
  bank_in_use: 'No se puede borrar el banco: hay exámenes vinculados. Elimina o reasigna esos exámenes primero.',
  bank_not_found:
    'Banco no encontrado o no disponible en tu escuela. El admin debe marcarlo como Oficial CALE, o usa un banco de tu escuela.',
  invalid_count: 'Elige al menos 10 preguntas para el simulacro personalizado.',
  insufficient_questions: 'La mezcla seleccionada no tiene suficientes preguntas disponibles.',
  exam_without_bank: 'Este examen no tiene banco de preguntas. Elige un banco antes de publicar.',
  exam_empty_bank: 'El banco del examen no tiene preguntas activas.',
  exam_needs_answer_review: 'Hay preguntas sin clave correcta. Revísalas antes de publicar.',
  exam_not_published: 'Publica el examen antes de asignarlo a un grupo.',
  exam_group_exists: 'Ese examen ya está asignado a ese grupo.',
  group_forbidden: 'No puedes asignar a un grupo que no es tuyo.',
  exam_closed: 'El examen no está disponible ahora.',
  attempts_exhausted: 'Ya no te quedan intentos.',
  attempt_finished: 'Ese intento ya fue finalizado.',
  attempt_not_found: 'No encontramos ese intento de examen.',
  attempt_not_finished: 'La revisión solo está disponible cuando el examen ya terminó.',
  question_not_found: 'Alguna pregunta del intento ya no está en el catálogo. Intenta de nuevo o contacta a tu instructor.',
  attempt_expired: 'Se acabó el tiempo del examen.',
  attempt_closed: 'El intento ya está cerrado.',
  attempt_open: 'Ya tienes un intento abierto de este examen.',
  attempt_reclaimed_retry: 'El intento anterior expiró. Intenta iniciar de nuevo.',
  wrong_current_password: 'La contraseña actual no es correcta.',
  password_change_required: 'Debes cambiar tu contraseña temporal antes de continuar.',
  rating_exists: 'Ya valoraste la aplicación. Solo se permite una valoración por cuenta.',
  comment_required: 'El comentario es obligatorio (mínimo 5 caracteres).',
  comment_too_long: 'El comentario es demasiado largo (máximo 500 caracteres).',
  group_not_found: 'Grupo o código no encontrado.',
  submission_exists: 'Ya entregaste esta actividad.',
  already_answered: 'Ya respondiste esta pregunta.',
  question_closed: 'La pregunta está cerrada.',
  session_ended: 'La sesión ya terminó.',
  session_not_found: 'Sala no encontrada.',
  game_not_found: 'Partida no encontrada.',
  game_ended: 'Esta partida ya terminó.',
  time_expired: 'Se acabó el tiempo de esta respuesta.',
  buzz_closed: 'El buzzer no está abierto.',
  buzz_taken: 'Otro equipo ya ganó el buzzer.',
  not_your_turn: 'Ahora responde otro jugador o equipo. Espera tu turno.',
  invalid_join_code: 'Código de sala inválido.',
  no_questions: 'No hay preguntas en el banco con esos filtros.',
  not_host: 'Solo el instructor de la sala puede controlar la actividad.',
  bank_required: 'No hay bancos de preguntas disponibles.',
  bank_inactive: 'Uno de los bancos seleccionados no está activo.',
  invalid_doubt_text: 'Escribe una duda de 3 a 280 caracteres.',
  doubt_not_found: 'Duda no encontrada.',
  already_voted: 'Ya votaste esta duda.',
  doubt_resolved: 'Esa duda ya está resuelta.',
  no_surprise_left: 'No quedan preguntas sorpresa en el banco.',
  surprise_unavailable: 'La sorpresa solo está disponible con una pregunta activa.',
  quick_unavailable: 'No se puede añadir una pregunta rápida ahora.',
  session_not_ended: 'La revancha solo se puede crear cuando la sesión terminó.',
  db_error: 'Error de base de datos. Inténtalo de nuevo.',
  db_schema_outdated:
    'La base de datos necesita una actualización. Recarga en unos segundos o contacta soporte.',
  timeout: 'La operación tardó demasiado. Inténtalo de nuevo.',
  enrollment_not_active: 'Debes estar activo en Programación para reservar clases.',
  enrollment_suspended: 'Tu acceso está suspendido. Pide a la escuela que te autorice de nuevo.',
  invalid_date_range: 'La fecha final debe ser posterior o igual a la inicial.',
  range_too_long: 'El rango máximo para publicar es de un año.',
  days_required: 'Selecciona al menos un día de la semana.',
  session_day_taken: 'Ya existe una clase programada para esa fecha.',
  class_already_started: 'No puedes editar una clase que ya comenzó.',
  class_cancelled: 'Esta clase está cancelada.',
  capacity_below_reserved: 'El cupo no puede ser menor que las reservas actuales.',
  day_already_reserved: 'Ya tienes una clase reservada ese día.',
  saturday_day_limit: 'Ya reservaste el máximo de clases permitidas este sábado.',
  daily_minutes_limit: 'Alcanzaste el límite diario de minutos de teoría de tu escuela.',
  schedule_overlap: 'Ya tienes una clase que se cruza con ese horario.',
  saturday_disabled: 'Las clases de sábado están desactivadas.',
  weekday_disabled: 'La escuela solo programa clases los sábados.',
  weekday_only: 'La escuela solo programa clases de lunes a viernes.',
  sunday_disabled: 'No se programan clases los domingos.',
  slot_not_assigned: 'Tu escuela aún no te ha asignado un horario.',
  slot_not_allowed: 'Ese horario no está habilitado para ti.',
  slot_required: 'Asigna un horario al estudiante.',
  day_not_allowed: 'No estás autorizado para clases en ese día.',
  day_type_required: 'Indica si el estudiante asiste en Semana o los sábados.',
  day_type_mismatch: 'El día asignado no coincide con los grupos habilitados de la escuela.',
  no_schedule_group: 'Activa al menos un grupo: entre semana o sábados.',
  invalid_license_category: 'La categoría de licencia no es válida.',
  license_category_required: 'Asigna la categoría de licencia del estudiante.',
  schedule_conflict: 'El instructor o el vehículo ya tienen clase en ese horario.',
  slot_taken: 'Ese horario ya tiene un estudiante asignado.',
  student_day_taken: 'El estudiante ya tiene una clase ese día.',
  student_not_authorized: 'El estudiante debe estar autorizado para asignar clases.',
  daily_hour_limit: 'El instructor ya alcanzó el máximo de 8 horas de manejo ese día.',
  theory_exam_not_authorized: 'El estudiante no está autorizado para examen teórico.',
  theory_exam_already_passed: 'El estudiante ya aprobó el examen teórico.',
  theory_exam_required: 'El estudiante debe aprobar el examen teórico primero.',
  theory_exam_not_configured: 'Configura el examen teórico oficial en Ajustes antes de continuar.',
  exam_not_authorized: 'Tu escuela debe autorizarte para presentar el examen teórico.',
  exam_not_assigned: 'Este examen no está disponible para tu escuela o grupo.',
  bank_not_visible:
    'Ese banco de preguntas no está disponible para tu cuenta. Elige un banco oficial o uno de tu escuela.',
  official_exam_not_mixable:
    'El examen teórico oficial de tu escuela no se puede usar en un simulacro personalizado. Elige otro examen publicado para practicar, o usa el simulacro oficial CALE.',
  single_attempt_exam_not_mixable:
    'Los exámenes de un solo intento no se pueden mezclar en un simulacro personalizado.',
  no_school: 'Debes estar vinculado a una escuela para continuar. Ve a Perfil → Tu escuela.',
  group_wrong_school: 'Este grupo pertenece a otra escuela.',
  theory_hours_incomplete: 'El estudiante debe completar las horas de teoría y taller.',
  balance_due_pending: 'Hay saldo pendiente. Registra el pago en Estudiantes antes de continuar.',
  practical_not_authorized: 'El estudiante no está autorizado para clases de manejo.',
  exam_slot_conflict: 'El estudiante ya tiene cita de examen en ese horario.',
  practical_not_eligible: 'Aún no cumples los requisitos para clases de manejo.',
  daily_not_found: 'El reto de hoy aún no está listo. Recarga la página.',
  daily_question_invalid: 'Esa pregunta no es parte del reto de hoy.',
  daily_already_answered: 'Ya respondiste esa pregunta del reto.',
  mistake_not_found: 'Esa pregunta ya no está en tu lista de repaso.',
  invalid_result: 'El resultado de la partida no es válido.',
  duel_full: 'Ese duelo ya tiene dos jugadores.',
  duel_not_playing: 'El duelo no está en curso.',
  duel_question_invalid: 'Esa pregunta no es parte del duelo.',
  duel_already_answered: 'Ya respondiste esa pregunta del duelo.',
  question_in_open_attempt: 'Esta pregunta está en un examen que tienes abierto. Termínalo antes de practicarla.',
  duel_not_found: 'No encontramos ese duelo o ya expiró. Revisa el código.',
  too_many_requests: 'Demasiados intentos. Espera unos minutos e inténtalo de nuevo.',
  upload_limit_reached: 'Alcanzaste el máximo de imágenes por hoy. Intenta mañana.',
  requests_blocked: 'El administrador desactivó el envío de solicitudes para tu cuenta.',
  cannot_block_admin: 'No puedes bloquear a un administrador.',
  already_reported: 'Ya reportaste esta pregunta. El administrador la está revisando.',
  invalid_report: 'Cuéntanos qué está mal en la pregunta.',
  exam_slot_full: 'El horario ya no tiene cupos disponibles.',
  exam_slot_closed: 'Ese horario de examen está cerrado. Elige otra hora.',
  exam_slot_not_found: 'Ese horario de examen ya no existe. Recarga la página.',
  exam_slot_past: 'Ese horario ya pasó. Elige una fecha y hora futuras.',
  exam_already_booked: 'Ya hay una cita de examen activa para este estudiante. Cancela esa cita antes de pedir otra.',
  exam_template_duplicate: 'Ya existe un horario ese mismo día a esa misma hora.',
  capacity_invalid: 'Los cupos deben ser un número entero, mínimo 1.',
  capacity_below_bookings: 'No puedes poner menos cupos que los estudiantes que ya están agendados.',
  slot_has_bookings: 'Hay estudiantes agendados en ese horario.',
  exam_cancel_too_late: 'Ya no se puede cancelar esta cita porque el plazo para cancelar terminó. Comunícate con tu escuela.',
  booking_not_found: 'No encontramos esa cita. Puede que ya esté cancelada.',
  hours_reason_required: 'Escribe el motivo del cambio de horas.',
  hours_invalid: 'El número de horas no es válido.',
  hours_unchanged: 'El nuevo total es igual al actual. No hay nada que cambiar.',
  exam_booking_too_soon: 'Ese horario es demasiado pronto. Elige una fecha con más días de anticipación.',
  exam_booking_too_far: 'Esa fecha está demasiado lejos. Elige una fecha más cercana.',
  invalid_shop_title: 'Escribe el título de la tienda.',
  invalid_shop_subtitle: 'Escribe una descripción corta de la tienda.',
  invalid_shop_cta: 'Escribe el texto del botón de pedido.',
  invalid_whatsapp: 'El WhatsApp debe tener entre 10 y 15 dígitos (con indicativo, ej. 573001234567).',
  invalid_product_name: 'Escribe el nombre del producto.',
  invalid_product_summary: 'Escribe una descripción corta del producto.',
  invalid_price: 'El precio debe estar entre $1.000 y $50.000.000 COP.',
  invalid_compare_price: 'El precio tachado debe ser mayor que el precio de venta.',
  invalid_stock: 'El stock debe estar entre 0 y 10.000.',
  shop_limit: 'Alcanzaste el máximo de productos del catálogo.',
  product_not_found: 'Producto no encontrado.',
  commercial_suspended: 'La presencia comercial está suspendida por Luz Verde.',
  commercial_profile_missing: 'Aún no has creado la ficha comercial.',
  commercial_not_eligible: 'Tu escuela aún no cumple los requisitos para publicarse en el directorio.',
  commercial_forbidden: 'No puedes administrar la presencia comercial de otra escuela.',
  commercial_school_not_found: 'Escuela no encontrada en el directorio comercial.',
  commercial_post_not_found: 'Publicación no encontrada.',
  commercial_promotion_not_found: 'Promoción no encontrada.',
  commercial_slug_required: 'El slug comercial es obligatorio para publicar.',
  commercial_sheet_incomplete: 'Completa la ficha comercial antes de publicar.',
  commercially_suspended: 'La vitrina comercial está suspendida.',
  invalid_commercial_whatsapp: 'El WhatsApp debe tener entre 10 y 15 dígitos (con indicativo, ej. 573001234567).',
  invalid_commercial_email: 'El correo público no es válido.',
  invalid_commercial_slug: 'El slug solo puede usar letras minúsculas, números y guiones.',
  invalid_commercial_event: 'Tipo de evento inválido.',
  invalid_promotion_window: 'La fecha final de la promoción debe ser igual o posterior a la inicial.',
  invalid_promotion_title: 'Escribe un título de promoción válido.'
};

/** Machine error code sent by the API (`detail` of the problem response), if any. */
export function apiErrorCode(error: unknown): string | null {
  if (!(error instanceof HttpErrorResponse)) {
    return null;
  }
  const detail = error.error?.detail;
  return typeof detail === 'string' ? detail : null;
}

function withSupportCode(message: string, error: unknown): string {
  const traceId = extractTraceId(error);
  if (!traceId) {
    return message;
  }
  const short = traceId.length > 12 ? traceId.slice(0, 12) : traceId;
  return `${message} (código: ${short})`;
}

export function mapApiError(error: unknown): string {
  if (!(error instanceof HttpErrorResponse)) {
    const name = error && typeof error === 'object' && 'name' in error
      ? String((error as { name?: string }).name)
      : '';
    if (name === 'TimeoutError') {
      return 'Kazu tardó demasiado en responder. Cierra el chat, espera unos segundos e intenta con una pregunta más corta o una consulta rápida.';
    }
    return withSupportCode('Ocurrió un error. Inténtalo de nuevo.', error);
  }

  if (error.status === 0) {
    return withSupportCode('No se pudo conectar con el servidor.', error);
  }

  const detail = typeof error.error?.detail === 'string' ? error.error.detail : null;
  const title = typeof error.error?.title === 'string' ? error.error.title : null;

  if ((detail === 'account_suspended' || detail === 'school_pending_approval') && title && title.trim()) {
    return title;
  }

  if (detail === 'internal_error'
      && title
      && title.trim()
      && title !== 'Unexpected error.') {
    return withSupportCode(title, error);
  }

  if (detail && messages[detail]) {
    return withSupportCode(messages[detail], error);
  }

  if (error.status === 401) {
    return withSupportCode(messages['unauthorized'], error);
  }

  if (error.status === 403) {
    return withSupportCode('No tienes permiso para esta acción.', error);
  }

  if (error.status === 404) {
    return withSupportCode('No se encontró el recurso solicitado.', error);
  }

  if (error.status >= 500) {
    return withSupportCode(messages['internal_error'], error);
  }

  if (title && title.trim() && title !== 'Unexpected error.') {
    return withSupportCode(title, error);
  }

  return withSupportCode('Ocurrió un error. Inténtalo de nuevo.', error);
}
