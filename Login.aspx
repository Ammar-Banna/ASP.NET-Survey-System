<%@ Page Title="Login" Language="C#" MasterPageFile="~/Site.Master" AutoEventWireup="true" CodeBehind="Login.aspx.cs" Inherits="survey_project.Login" %>

<asp:Content ID="BodyContent" ContentPlaceHolderID="MainContent" runat="server">
    <div class="row justify-content-center mt-5 pt-4 m-0">
        <div class="col-11 col-sm-8 col-md-6 col-lg-4 p-0">
            <div class="card shadow border-0 rounded-4">
                <div class="card-body p-4 p-md-5">
                    
                    <div class="text-center mb-4">
                        <i class="bi bi-shield-lock text-primary" style="font-size: 3.5rem;"></i>
                        <h3 class="fw-bold mt-2">Admin Login</h3>
                        <p class="text-muted small">Enter your credentials to access the dashboard</p>
                    </div>

                    <div class="form-floating mb-3">
                        <asp:TextBox ID="txtUser" runat="server" CssClass="form-control" placeholder="Username" required="required" style="max-width: 100%;"></asp:TextBox>
                        <label>Username</label>
                    </div>

                    <div class="form-floating mb-4">
                        <asp:TextBox ID="txtPass" runat="server" CssClass="form-control" TextMode="Password" placeholder="Password" required="required" style="max-width: 100%;"></asp:TextBox>
                        <label>Password</label>
                    </div>

                    <div class="d-grid mt-4">
                        <asp:Button ID="btnSubmitLogin" runat="server" Text="Login" CssClass="btn btn-primary btn-lg shadow-sm w-100" style="max-width: 100%;" OnClick="btnLogin_Click" />
                    </div>

                    <div class="text-center mt-3">
                        <asp:Label ID="lblMsg" runat="server" CssClass="fw-bold small"></asp:Label>
                    </div>

                </div>
            </div>
        </div>
    </div>
    <br><br><br><br><br>
</asp:Content>