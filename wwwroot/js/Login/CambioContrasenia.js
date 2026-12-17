let TxtUsuarioCambio = $("#TxtUsuarioCambio");
let TxtCodigo = $("#TxtCodigo");
let TxtPassChange = $("#TxtPassChange");
let TxtPassChangeConfrim = $("#TxtPassChangeConfrim");
let btnUpdateContra = $("#btnUpdateContra");

$(document).ready(function () {

});
//eventos
btnUpdateContra.on('click', () => {
    let formularioValido = validarDatosUpdateContra(TxtUsuarioCambio.val(), TxtCodigo.val(), TxtPassChange.val(), TxtPassChangeConfrim.val());
    if (formularioValido === true) {
        LimpiarObjetoUsuario();
        objUser.ACCION = 'CONTRA';
        objUser.USUARIO = TxtUsuarioCambio.val().trim();
        objUser.CONTRASENIA = TxtPassChange.val();
        objUser.CODIGO = TxtCodigo.val();
        ActualizarUsuario();
    } else {
        Swal.fire({
            title: 'Error!',
            icon: 'error',
            text: `${formularioValido}`
        });
    }
});

//funciones
function validarDatosUpdateContra(Usuario, Codigo, PassW, PassWConfirm) {
    const regexPass = /^(?=.*[A-Za-z])(?=.*\d)\S{8,}$/;

    if (!Usuario.trim()) return 'Escribe tu usuario o correo.';
    //primero revisamos que se cumpla cada uno por separado para que encaso de que no detener la funcion y retornar el error de acuerdo al dato erroneo
    if (!Codigo.trim()) return 'La contraseña temporal es requerida';
    if (/\s/.test(Codigo)) {
        return 'Quite los espacios de la contraseña temporal.';
    }
    if (!PassW.trim()) return 'La contraseña es requerida';
    if (!PassWConfirm.trim()) return 'La confirmación de la contraseña es requerida';
    if (/\s/.test(PassW)) {
        return 'Quite los espacios de la contraseña.';
    }
    if (/\s/.test(PassWConfirm)) {
        return 'Quite los espacios de la contraseña.';
    }

    if (!regexPass.test(PassW)) return 'La contraseña debe tener mínimo 8 caracteres, una letra y un número, sin espacios.';
    if (PassW !== PassWConfirm) return 'La contraseña no está confirmada; no coinciden.';
    //finalmente nos aseguramos que todo este bien para retonar un exito 
    return true
};

function LimpiarFormularioContra() {
    TxtUsuarioCambio.val('');
    TxtCodigo.val('');
    TxtPassChange.val('');
    TxtPassChangeConfrim.val('');
};

//ajax
function ActualizarUsuario() {
    $.ajax({
        contentType: "application/json; charset=utf-8",
        url: '/Login/UsuarioWeb',
        type: "POST",
        data: JSON.stringify(objUser),
        cache: false,
        success: function (data) {
            const mensaje = data && data.mensaje
                ? data.mensaje
                : (data && data.datos && data.datos.length > 0 ? data.datos[0].mensaje : null);

            if (data && data.exito && data.datos && data.datos.length > 0 &&
                data.datos[0].mensaje === 'OK') {
                Swal.fire({
                    title: "AVISO!!",
                    text: "El usuario se actualizó correctamente.",
                    icon: "success"
                }).then(() => {
                    LimpiarFormularioContra();
                    window.location.href = '/Home/Index';
                });
            } else {
                Swal.fire({
                    title: "ERROR!!",
                    text: mensaje || 'No fue posible cambiar la contraseña.',
                    icon: "error"
                });
            }
        },
        error: function () {
            Swal.fire({ title: "ERROR!!", text: `Ocurrió un error al iniciar sesión.`, icon: "error" });
        }
    });
};
