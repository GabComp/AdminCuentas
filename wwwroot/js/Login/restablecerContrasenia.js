let TxtMailContra = $("#TxtMailContra");
let TxtMailContraConfirm = $("#TxtMailContraConfirm");
let btnBackIndex = $("#btnBackIndex");
let btnContinuarContra = $("#btnContinuarContra");

//objetos
let objPrepararCorreo = {
    ACCION: '',
    USUARIO: '',
    CONTRASENIA: '',
    CORREO_ELECTRONICO: '',
    TELEFONO_CEL: '',
    MOTIVO_BAJA: '',
    ID_USUARIO: ''
};

let objDatosRecuperacion = {
    UserDatos: objPrepararCorreo
};

//eventos
btnBackIndex.on('click', () => {
    window.location.href = '/Home/Index';
});

btnContinuarContra.on('click', () => {
    let restablecimientoValido = ValidarCorreos(TxtMailContra.val(), TxtMailContraConfirm.val());
    if (restablecimientoValido === true) {
        objDatosRecuperacion.UserDatos.ACCION = 'CORR';
        objDatosRecuperacion.UserDatos.CORREO_ELECTRONICO = TxtMailContra.val().trim();

        PrepararRestablecimiento();
    } else {
        Swal.fire({
            title: 'Error!',
            icon: 'error',
            text: `${restablecimientoValido}`
        });
    }
});

//funciones
function ValidarCorreos(Mail, MailConfirm) {
    const regexMail = /^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$/;

    if (!Mail.trim()) return 'El correo es requerido.';
    if (!MailConfirm.trim()) return 'La confirmación del correo es requerida.';

    if (!regexMail.test(Mail)) return 'Ingresa un correo válido.';
    if (!regexMail.test(MailConfirm)) return 'Ingresa un correo válido.';
    if (Mail !== MailConfirm) return 'El correo no está confirmado; los correos no coinciden.';
    return true;
}

function LimpiarFormularioContras() {
    TxtMailContra.val('');
    TxtMailContraConfirm.val('');
}

//ajax
function PrepararRestablecimiento() {
    $.ajax({
        contentType: "application/json; charset=utf-8",
        url: '/Login/Restablecimiento',
        type: "POST",
        data: JSON.stringify(objDatosRecuperacion),
        cache: false,
        success: function (data) {
            if (data.exito) {
                Swal.fire({
                    title: "AVISO!!",
                    text: `${data.mensaje}`,
                    icon: "success"
                }).then(() => {
                    LimpiarFormularioContras();
                    window.location.href = '/Home/Index';
                });
            } else {
                Swal.fire({ title: "ERROR!!", text: `${data.mensaje}`, icon: "error" });
            }
        },
        error: function () {
            Swal.fire({ title: "ERROR!!", text: `Ocurrió un error al iniciar sesión.`, icon: "error" });
        }
    });
}
