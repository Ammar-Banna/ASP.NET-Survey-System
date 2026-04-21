<%@ Page Title="About" Language="C#" MasterPageFile="~/Site.Master" AutoEventWireup="true" CodeBehind="About.aspx.cs" Inherits="survey_project.About" %>

<asp:Content ID="BodyContent" ContentPlaceHolderID="MainContent" runat="server">
    <main aria-labelledby="title" class="container mt-5">
        <div class="row justify-content-center">
            <div class="col-md-8 col-lg-6">
                
                <div class="card shadow-sm border-0 rounded-4 mb-4">
                    <div class="card-body text-center p-5">
                        <div class="mb-4">
                            <i class="bi bi-ui-checks-grid text-primary" style="font-size: 4rem;"></i>
                        </div>
                        <h2 id="title" class="text-primary fw-bold mb-3">Survey Management System</h2>
                        <p class="text-muted lead mb-0">
                            A comprehensive application system for collecting, managing, and analyzing survey data.
                        </p>
                    </div>
                </div>

                <div class="card shadow-sm border-0 border-start border-primary border-4 rounded-3 bg-light">
                    <div class="card-body p-4 d-flex align-items-center">
                        <div class="me-4">
                            <i class="bi bi-person-workspace text-primary" style="font-size: 2.5rem;"></i>
                        </div>
                        <div>
                            <h6 class="text-uppercase text-muted fw-bold mb-1" style="letter-spacing: 1px; font-size: 0.85rem;">Developed By</h6>
                            <h4 class="text-dark fw-bold mb-0">Ammar Mohammed Al-Banna</h4>
                        </div>
                    </div>
                </div>

            </div>
        </div>
    </main>
    <br><br><br><br><br><br><br><br>
</asp:Content>