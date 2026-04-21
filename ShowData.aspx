<%@ Page Title="Show Data" Language="C#" MasterPageFile="~/Site.Master" AutoEventWireup="true" CodeBehind="ShowData.aspx.cs" Inherits="survey_project.ShowData" %>

<asp:Content ID="BodyContent" ContentPlaceHolderID="MainContent" runat="server">
    <main class="container mt-4">
        
        <div class="card shadow-sm mb-4 border-0">
            <div class="card-body bg-light rounded">
                <div class="row align-items-center">
                    <div class="col-md-4">
                        <h2 class="m-0 text-primary">Survey Responses</h2>
                    </div>
                    <div class="col-md-5">
                        <div class="input-group">
                            <span class="input-group-text bg-white"><i class="bi bi-search"></i></span>
                            <asp:TextBox ID="txtSearch" runat="server" CssClass="form-control" placeholder="Search by name or email..."></asp:TextBox>
                            <asp:Button ID="btnSearch" runat="server" Text="Search" CssClass="btn btn-primary" OnClick="btnSearch_Click" />
                        </div>
                    </div>
                    <div class="col-md-3 text-end">
                        <asp:Button ID="btnExportExcel" runat="server" Text="Export Excel" CssClass="btn btn-success btn-sm" OnClick="btnExportExcel_Click" />
                        <asp:Button ID="btnLogout" runat="server" Text="Logout" CssClass="btn btn-outline-secondary btn-sm ms-2" OnClick="btnLogout_Click" />
                    </div>
                </div>
            </div>
        </div>

        <asp:Label ID="lblAdminMsg" runat="server" CssClass="fw-bold d-block mb-3"></asp:Label>

        <div class="card shadow-sm mb-5 border-0">
            <div class="card-header bg-dark text-white">
                <h5 class="m-0"><i class="bi bi-table me-2"></i>Responses Management</h5>
            </div>
            <div class="card-body p-0">
                <div class="table-responsive">
                    <asp:GridView ID="gvResults" runat="server" CssClass="table table-hover align-middle m-0" 
                        AutoGenerateColumns="false" DataKeyNames="ResponseID"
                        OnRowEditing="gvResults_RowEditing" 
                        OnRowUpdating="gvResults_RowUpdating" 
                        OnRowCancelingEdit="gvResults_RowCancelingEdit" 
                        OnRowDeleting="gvResults_RowDeleting">
                        
                        <HeaderStyle CssClass="table-light" />
                        <Columns>
                            <asp:BoundField DataField="ResponseID" HeaderText="ID" ReadOnly="true" ItemStyle-Width="50px" />
                            
                            <asp:TemplateField HeaderText="Full Name">
                                <ItemTemplate><%# Eval("FullName") %></ItemTemplate>
                                <EditItemTemplate>
                                    <asp:TextBox ID="txtGridName" runat="server" Text='<%# Bind("FullName") %>' CssClass="form-control form-control-sm"></asp:TextBox>
                                </EditItemTemplate>
                            </asp:TemplateField>

                            <asp:TemplateField HeaderText="Email Address">
                                <ItemTemplate><%# Eval("Email") %></ItemTemplate>
                                <EditItemTemplate>
                                    <asp:TextBox ID="txtGridEmail" runat="server" Text='<%# Bind("Email") %>' CssClass="form-control form-control-sm"></asp:TextBox>
                                </EditItemTemplate>
                            </asp:TemplateField>

                            <asp:BoundField DataField="Gender" HeaderText="Gender" ReadOnly="true" />
                            <asp:BoundField DataField="Age" HeaderText="Age" ReadOnly="true" />
                            <asp:BoundField DataField="Country" HeaderText="Country" ReadOnly="true" />
                            <asp:BoundField DataField="Skills" HeaderText="Skills" ReadOnly="true" />

                            <asp:TemplateField HeaderText="Actions" ItemStyle-Width="180px" ItemStyle-CssClass="text-center">
                                <ItemTemplate>
                                    <asp:LinkButton ID="btnEdit" runat="server" CommandName="Edit" CssClass="btn btn-outline-primary btn-sm me-1"><i class="bi bi-pencil"></i> Edit</asp:LinkButton>
                                    <asp:LinkButton ID="btnDelete" runat="server" CommandName="Delete" CssClass="btn btn-outline-danger btn-sm" OnClientClick="return confirm('Delete this record?');">Delete</asp:LinkButton>
                                </ItemTemplate>
                                <EditItemTemplate>
                                    <asp:LinkButton ID="btnUpdate" runat="server" CommandName="Update" CssClass="btn btn-success btn-sm me-1">Save</asp:LinkButton>
                                    <asp:LinkButton ID="btnCancel" runat="server" CommandName="Cancel" CssClass="btn btn-secondary btn-sm">Cancel</asp:LinkButton>
                                </EditItemTemplate>
                            </asp:TemplateField>
                        </Columns>
                    </asp:GridView>
                </div>
            </div>
        </div>

        <h4 class="mb-3 text-muted">Summary Cards</h4>
        <div class="row">
            <asp:Repeater ID="Repeater1" runat="server">
                <ItemTemplate>
                    <div class="col-md-3 mb-3">
                        <div class="card h-100 shadow-sm border-0 bg-light">
                            <div class="card-body">
                                <h6 class="fw-bold mb-1"><%# Eval("FullName") %></h6>
                                <small class="text-muted d-block mb-2"><%# Eval("Email") %></small>
                                <span class="badge bg-secondary"><%# Eval("Country") %></span>
                            </div>
                        </div>
                    </div>
                </ItemTemplate>
            </asp:Repeater>
        </div>

    </main>
</asp:Content>