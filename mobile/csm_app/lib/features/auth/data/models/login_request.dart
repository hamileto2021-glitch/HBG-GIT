class LoginRequest {
  const LoginRequest({
    required this.email,
    required this.password,
    this.code,
    this.deviceName,
  });

  final String email;
  final String password;
  final String? code;
  final String? deviceName;

  Map<String, dynamic> toJson() {
    return <String, dynamic>{
      'email': email,
      'password': password,
      if (code?.isNotEmpty ?? false) 'code': code,
      'deviceName': deviceName,
    };
  }
}
