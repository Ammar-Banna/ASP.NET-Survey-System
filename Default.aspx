<%@ Page Title="Home Page" Language="C#" MasterPageFile="~/Site.Master" AutoEventWireup="true" CodeBehind="Default.aspx.cs" Inherits="survey_project._Default" %>

<asp:Content ID="BodyContent" ContentPlaceHolderID="MainContent" runat="server">
    <main class="container mt-5">
        <div class="row justify-content-center">
            <section class="col-md-9 col-lg-7">
                
                <div class="card shadow-sm mb-4 border-0 border-top border-primary border-4 rounded-3">
                    <div class="card-body p-4">
                        <h1 id="surveyTitle" class="card-title h2 text-center text-primary mb-3">User Survey</h1>
                        <p class="text-muted text-center mb-0">Please take a moment to fill out our survey. Your feedback is highly appreciated.</p>
                    </div>
                </div>

                <div class="text-center mb-3">
                    <asp:Label ID="lblMessage" runat="server" CssClass="fw-bold fs-5"></asp:Label>
                </div>

                <asp:Panel ID="pnlSurveyForm" runat="server">
                    
                    <div class="card shadow-sm mb-4 rounded-3">
                        <div class="card-body p-4">
                            <label class="form-label fw-bold h6 mb-3">Email Address <span class="text-danger">*</span></label>
                            <asp:TextBox ID="txtEmail" runat="server" CssClass="form-control form-control-lg blur-validate" TextMode="Email" placeholder="your.email@example.com" required="required"></asp:TextBox>
                            <div class="invalid-feedback">Please enter a valid email address.</div>
                        </div>
                    </div>

                    <div class="card shadow-sm mb-4 rounded-3">
                        <div class="card-body p-4">
                            <label class="form-label fw-bold h6 mb-3">Full Name <span class="text-danger">*</span></label>
                            <asp:TextBox ID="txtName" runat="server" CssClass="form-control form-control-lg blur-validate" placeholder="Your name" required="required"></asp:TextBox>
                            <div class="invalid-feedback">Full name is required.</div>
                        </div>
                    </div>

                    <div class="card shadow-sm mb-4 rounded-3">
                        <div class="card-body p-4">
                            <label class="form-label fw-bold h6 mb-3">What is your age range? <span class="text-danger">*</span></label>
                            <asp:DropDownList ID="ddlAge" runat="server" CssClass="form-select form-select-lg blur-validate" required="required"></asp:DropDownList>
                            <div class="invalid-feedback">Please select your age range.</div>
                        </div>
                    </div>

                    <div class="card shadow-sm mb-4 rounded-3">
                        <div class="card-body p-4">
                            <label class="form-label fw-bold h6 mb-3">What is your gender? <span class="text-danger">*</span></label>
                            <div class="mt-2 text-start px-2" id="genderContainer">
                                <asp:RadioButtonList ID="rblGender" runat="server" RepeatDirection="Vertical" CssClass="w-100 form-check-list"></asp:RadioButtonList>
                            </div>
                            <div id="genderFeedback" class="custom-invalid-feedback">Please select your gender.</div>
                        </div>
                    </div>

                    <div class="card shadow-sm mb-4 rounded-3">
                        <div class="card-body p-4">
                            <label class="form-label fw-bold h6 mb-3">Which country are you from? <span class="text-danger">*</span></label>
                            <asp:DropDownList ID="ddlCountry" runat="server" CssClass="form-select form-select-lg blur-validate" required="required"></asp:DropDownList>
                            <div class="invalid-feedback">Please select your country.</div>
                        </div>
                    </div>

                    <div class="card shadow-sm mb-5 rounded-3">
                        <div class="card-body p-4">
                            <label class="form-label fw-bold h6 mb-3">Which of these skills do you possess? (Optional)</label>
                            <div class="mt-2 text-start px-2">
                                <asp:CheckBoxList ID="cblSkills" runat="server" RepeatDirection="Vertical" CssClass="w-100 form-check-list"></asp:CheckBoxList>
                            </div>
                        </div>
                    </div>

                    <div class="d-grid gap-3 d-md-flex justify-content-md-center mb-5">
                        <asp:Button ID="btnSubmit" runat="server" Text="Submit Survey" CssClass="btn btn-primary btn-lg px-5 shadow-sm" OnClick="btnSubmit_Click" OnClientClick="return validateAndSubmit(this);" />
                        <asp:Button ID="btnClear" runat="server" Text="Clear Form" CssClass="btn btn-outline-secondary btn-lg px-5 shadow-sm" OnClick="btnClear_Click" formnovalidate="true" />
                    </div>
                    
                </asp:Panel>

            </section>
        </div>
    </main>

    <script type="text/javascript">
document.addEventListener('DOMContentLoaded', function() {
    var inputs = document.querySelectorAll('.blur-validate');
            
    inputs.forEach(function(input) {
        input.addEventListener('blur', function() {
            if (!this.checkValidity()) {
                this.classList.add('is-invalid');
            }
        });
        input.addEventListener('input', function() {
            this.classList.remove('is-invalid');
        });
        input.addEventListener('change', function() {
            this.classList.remove('is-invalid');
        });
    });
            
    var genderRadios = document.querySelectorAll('#genderContainer input[type="radio"]');
    genderRadios.forEach(function(r) {
        r.addEventListener('change', function() {
            document.getElementById('genderFeedback').style.display = 'none';
        });
    });
});

function validateAndSubmit(btn) {
    var form = btn.form;
    var isValid = true;

    if (!form.checkValidity()) {
        isValid = false;
        var inputs = form.querySelectorAll('.blur-validate');
        inputs.forEach(function(input) {
            if (!input.checkValidity()) input.classList.add('is-invalid');
        });
    }

    var genderRadios = document.querySelectorAll('#genderContainer input[type="radio"]');
    var isGenderSelected = Array.from(genderRadios).some(r => r.checked);
    if (!isGenderSelected) {
        document.getElementById('genderFeedback').style.display = 'block';
        isValid = false;
    }

    if (isValid) {
        setTimeout(function() {
            btn.style.display = 'none';
            var disabledBtn = document.createElement('button');
            disabledBtn.className = btn.className;
            disabledBtn.disabled = true;
            disabledBtn.innerHTML = 'Submitting... Please Wait';
            btn.parentNode.insertBefore(disabledBtn, btn.nextSibling);
        }, 10);
        return true; 
    } else {
        if (form.reportValidity) { form.reportValidity(); }
        return false;
    }
}
    </script>

    <style>
        .form-check-list table { width: 100%; border-collapse: separate; border-spacing: 0 8px; }
        .form-check-list td { padding: 8px 15px; background-color: #f8f9fa; border: 1px solid #dee2e6; border-radius: 8px; transition: background-color 0.2s; }
        .form-check-list td:hover { background-color: #e9ecef; }
        .form-check-list input[type="radio"], .form-check-list input[type="checkbox"] { margin-right: 12px; transform: scale(1.2); cursor: pointer; }
        .form-check-list label { font-size: 1.1rem; cursor: pointer; color: #495057; display: inline; }
        .custom-invalid-feedback { display: none; color: #dc3545; font-size: 0.875em; margin-top: 0.5rem; }
        .submit-success-card { border-top-color: #198754 !important; }
    </style>
</asp:Content>