let TxtUserUpdate = $("#TxtUserUpdate");
let TxtMailUpdate = $("#TxtMailUpdate");
let TxtMailConfirmUpdate = $("#TxtMailConfirmUpdate");
let TxtPassActualUpdate = $("#TxtPassActualUpdate");
let TxtPassUpdate = $("#TxtPassUpdate");
let TxtPassConfrimUpdate = $("#TxtPassConfrimUpdate");
let TxtNewTelUpdate = $("#TxtNewTelUpdate");
let btnUpdate = $("#btnUpdate");
let btnLogOut = $("#btnLogOut");

$(document).ready(function () {
    CargarDatosUsuario();
});

//eventos
btnUpdate.on('click', () => {
    let formularioValido = validarDatosUpdate(TxtUserUpdate.val(), TxtMailUpdate.val(), TxtMailConfirmUpdate.val(), TxtPassActualUpdate.val(), TxtPassUpdate.val(), TxtPassConfrimUpdate.val(), TxtNewTelUpdate.val());
    if (formularioValido === true) {
        objUser.ACCION = 'ACT';
        objUser.USUARIO = TxtUserUpdate.val();
        objUser.CORREO_ELECTRONICO = TxtMailUpdate.val();
        // La nueva contraseña es opcional; la actual confirma los cambios.
        objUser.CONTRASENIA = TxtPassUpdate.val();
        objUser.CONTRASENIA_ACTUAL = TxtPassActualUpdate.val();
        objUser.TELEFONO_CEL = TxtNewTelUpdate.val();
        ActualizarUsuario();
    } else {
        Swal.fire({
            title: 'Error!',
            icon: 'error',
            text: `${formularioValido}`
        });
    }
});

btnLogOut.on('click', () => {
    CerrarSesion();
});

TxtNewTelUpdate.on('input', function () {
    this.value = this.value.replace(/[^0-9]/g, '').substring(0, 10);
});

TxtUserUpdate.on('input', function () {
    this.value = this.value.replace(' ', '');
});

//funciones
function validarDatosUpdate(Usuario, Mail, MailConfirm, PassActual, PassW, PassWConfirm, Tel) {
    const regexMail = /^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\.[a-zA-Z]{2,}$/;
    const regexTel = /^\d{10}$/;
    const regexName = /^[A-Za-zÁÉÍÓÚáéíóúÑñ ]+$/;
    const regexPass = /^(?=.*[A-Za-z])(?=.*\d)\S{8,}$/;

    //primero revisamos que se cumpla cada uno por separado para que encaso de que no detener la funcion y retornar el error de acuerdo al dato erroneo
    if (!Usuario.trim()) return 'El Usuario es requerido';
    if (/\s/.test(Usuario)) {
        return 'No se permiten espacios en el nombre de usuario.';
    }
    if (!Mail.trim()) return 'El Correo es requerido';
    if (!MailConfirm.trim()) return 'Confirmar el Correo es requerido';
    if (!PassActual) return 'Escribe tu contraseña actual para confirmar los cambios.';
    if (!Tel.trim()) return 'El teléfono es requerido';

    if (!regexMail.test(Mail)) return 'Ingresa un correo válido.';
    if (!regexMail.test(MailConfirm)) return 'Ingresa un correo válido.';
    if (!regexName.test(Usuario)) return 'El nombre debe contener solo letras.'
    if (Mail !== MailConfirm) return 'El correo no está confirmado; los correos no coinciden.';
    if (PassW || PassWConfirm) {
        if (!regexPass.test(PassW)) return 'La nueva contraseña debe tener mínimo 8 caracteres, una letra y un número, sin espacios.';
        if (PassW !== PassWConfirm) return 'La nueva contraseña no está confirmada; no coinciden.';
    }
    if (!regexTel.test(Tel)) return 'Ingresa un número de teléfono válido (10 dígitos).';
    //finalmente nos aseguramos que todo este bien para retonar un exito 
    return true
}

function LimpiarFormularioUpdate() {
    TxtPassActualUpdate.val('');
    TxtPassUpdate.val('');
    TxtPassConfrimUpdate.val('');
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
                    LimpiarFormularioUpdate();
                    window.location.href = '/Home/Index';
                });
            } else {
                Swal.fire({
                    title: "ERROR!!",
                    text: mensaje || 'No fue posible actualizar los datos.',
                    icon: "error"
                });
            }
        },
        error: function () {
            Swal.fire({ title: "ERROR!!", text: `Ocurrió un error al iniciar sesión.`, icon: "error" });
        }
    });
};

function CargarDatosUsuario() {
    $.get('/Login/CargarDatosUsuario', function (resp) {
        if (resp.usuario.mensaje > 0) {
            TxtUserUpdate.val(resp.usuario.NOMBRE);
            TxtMailUpdate.val(resp.usuario.CORREO);
            TxtMailConfirmUpdate.val(resp.usuario.CORREO);
            TxtNewTelUpdate.val(resp.usuario.mensaje2);
        } else {
            Swal.fire({ title: "Aviso!!", text: `No se encontraron usuarios.`, icon: "warning" });
        }
    });
};

function CerrarSesion() {
    $.post('/Login/CerrarSesion', function (resp) {
        if (resp.ok) {
            window.location.href = '/Home/Index';
        }
    }).fail(function () {
        window.location.href = '/Home/Index';
    });
}