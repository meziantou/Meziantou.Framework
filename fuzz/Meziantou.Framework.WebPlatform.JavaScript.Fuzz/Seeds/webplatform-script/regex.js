const input = document.querySelector("input");
input.pattern = "(".repeat(20000) + "a" + ")".repeat(20000);
input.value = "a";
document.title = input.checkValidity();
/((a+)+)+$/v.test("a".repeat(30) + "!");
